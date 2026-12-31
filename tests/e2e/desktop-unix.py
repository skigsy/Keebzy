"""Isolated native desktop checks. No owner approvals or TCC changes."""
import json
import os
from pathlib import Path
import subprocess
import sys
import time

assert os.environ["GITHUB_ACTIONS"] == "true" and os.environ["RUNNER_ENVIRONMENT"] == "github-hosted"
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

mac = sys.platform == "darwin"
if mac:
    import ApplicationServices as ax
    import Quartz
    print("Accessibility", ax.AXIsProcessTrusted(), "Screen Recording", Quartz.CGPreflightScreenCaptureAccess())
    fixture = subprocess.Popen([sys.executable, "-I", "-c", """
import AppKit as a
app = a.NSApplication.sharedApplication()
app.setActivationPolicy_(a.NSApplicationActivationPolicyRegular)
class Callback(a.NSObject):
    def exercise_(self, sender):
        sender.setTitle_("Observed")
cb = Callback.alloc().init()
w = a.NSWindow.alloc().initWithContentRect_styleMask_backing_defer_(
    ((200, 200), (480, 240)), a.NSWindowStyleMaskTitled | a.NSWindowStyleMaskClosable,
    a.NSBackingStoreBuffered, False)
w.setTitle_("NativeTest")
b = a.NSButton.buttonWithTitle_target_action_("Exercise", cb, "exercise:")
b.setFrame_(((140, 96), (200, 40)))
w.contentView().addSubview_(b)
w.makeKeyAndOrderFront_(None)
app.activateIgnoringOtherApps_(True)
app.run()
"""])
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


def mode(value):
    # Test installation only. No live profile, approval or consent changes.
    subprocess.run([exe, "mode", "set", value, "default"], check=True)


def observe():
    text, r = call("list_windows")
    assert not r["isError"], text
    window = json.loads(text)["windows"][0]
    assert window["pid"] == fixture.pid and window["title"] == "NativeTest", "fixture lost focus"
    token = window["window"]
    text, r = call("get_window_state", window=token)
    assert not r["isError"], text
    button = next(e for e in json.loads(text)["elements"] if e["name"] == "Exercise")
    return {"window": token, "element": button["element"], "action": "invoke"}


time.sleep(3)
mode("passenger")
if mac and not ax.AXIsProcessTrusted():
    text, r = call("list_windows")
    assert r["isError"] and "Accessibility" in text, text
    print("Accessibility denied. No interactive actions tested.")
else:
    args = observe()
    text, r = call("desktop_action", **args)
    assert r["isError"] and "passenger" in text, text
    text, r = call("screenshot", window=args["window"])
    if mac and not Quartz.CGPreflightScreenCaptureAccess():
        assert r["isError"] and "Screen Recording" in text, text
    else:
        assert len(r["content"]) == 2 and r["content"][1]["data"].startswith("iVBOR"), text
        print("Observed native fixture and captured window PNG")
    mode("autopilot")
    text, r = call("desktop_action", **args)
    assert r["isError"], "stale observation survived a mode change"
    args = observe()
    text, r = call("desktop_action", **args)
    assert not r["isError"], text
    time.sleep(.6)
    text, r = call("get_window_state", window=args["window"])
    assert "Observed" in text, text
    text, r = call("desktop_action", **args)
    assert r["isError"], "reused a consumed control"
    print("Real native MCP action, readback, Passenger and stale tokens passed")
    if mac:
        def escape(down):
            Quartz.CGEventPost(Quartz.kCGHIDEventTap, Quartz.CGEventCreateKeyboardEvent(None, 53, down))
    else:
        def escape(down):
            subprocess.run(["xdotool", "keydown" if down else "keyup", "Escape"], check=True)
    try:
        escape(True)
        time.sleep(.4)
    finally:
        escape(False)
    text, r = call("list_windows")
    assert r["isError"] and "stopped" in text.lower(), text
    print("Escape stopped MCP")
fixture.terminate()
fixture.wait(timeout=10)
mcp.stdin.close()
mcp.wait(timeout=10)
subprocess.run([exe, "upgrade"], check=True)
if (root/"state/control.json").exists():
    assert json.loads((root/"state/control.json").read_text())["state"] == "stopped"
subprocess.run([exe, "remove"], check=True)
assert not root.exists()
