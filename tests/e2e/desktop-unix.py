"""Isolated native desktop checks. No owner approvals or TCC changes."""
import json
import os
from pathlib import Path
import subprocess
import sys
import time

assert os.environ["GITHUB_ACTIONS"] == "true"
root = Path(os.environ["RUNNER_TEMP"]) / "desktop trial"
exe = root / "keebzy"
subprocess.run(["target/release/keebzy", "install", "desktop", "--root", root], check=True)
subprocess.run([exe, "verify"], check=True)
mcp = subprocess.Popen([exe, "mcp"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)


def call(name, **args):
    msg = {"jsonrpc": "2.0", "id": 1, "method": "tools/call",
           "params": {"name": name, "arguments": args}}
    mcp.stdin.write(json.dumps(msg) + "\n")
    mcp.stdin.flush()
    r = json.loads(mcp.stdout.readline())["result"]
    return r["content"][0]["text"], r


mcp.stdin.write(json.dumps({"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18","clientInfo":{"name":"Fixture","version":"1"},"capabilities":{}}})+"\n")
mcp.stdin.flush()
assert "result" in json.loads(mcp.stdout.readline())
assert subprocess.run([exe, "remove"], capture_output=True).returncode != 0
if sys.platform == "darwin":
    import ApplicationServices as ax
    import Quartz
    print("Accessibility", ax.AXIsProcessTrusted(), "Screen Recording", Quartz.CGPreflightScreenCaptureAccess())
    text, r = call("list_windows")
    if not ax.AXIsProcessTrusted():
        assert r["isError"] and "Accessibility" in text, text
else:
    fixture = subprocess.Popen(["/usr/bin/python3", "-c", """
import gi
gi.require_version('Gtk','3.0')
from gi.repository import Gtk
w=Gtk.Window(title='NativeTest')
b=Gtk.Button(label='Exercise')
b.connect('clicked', lambda _: b.set_label('Observed'))
w.add(b)
w.show_all()
w.present()
Gtk.main()
"""])
    time.sleep(2)
    text, r = call("list_windows")
    assert not r["isError"], text
    window = json.loads(text)["windows"][0]
    assert window["pid"] == fixture.pid
    token = window["window"]
    text, r = call("get_window_state", window=token)
    assert "Exercise" in text, text
    text, r = call("screenshot", window=token)
    assert r["content"][1]["data"].startswith("iVBOR"), text
    # Exercise the native dispatch primitive only against our own process.
    sys.path.insert(0, str(root))
    import companion
    driver = companion.Linux()
    identity, frame = driver.active()
    assert identity[0] == fixture.pid
    node = next(x for x in frame if x.name == "Exercise")
    assert driver.dispatch(node, "invoke", "")
    time.sleep(.5)
    assert node.name == "Observed"
    print("X11 real GTK observation, PNG and AT-SPI invocation passed")
    subprocess.run(["xdotool", "keydown", "Escape"], check=True)
    time.sleep(.4)
    subprocess.run(["xdotool", "keyup", "Escape"], check=True)
    text, r = call("list_windows")
    assert r["isError"] and "stopped" in text.lower(), text
    fixture.terminate()
    fixture.wait()
mcp.stdin.close()
mcp.wait(timeout=10)
time.sleep(1)
subprocess.run([exe, "upgrade"], check=True)
subprocess.run([exe, "remove"], check=True)
assert not root.exists()
