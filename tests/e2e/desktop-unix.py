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


def call(name, pending=None, **args):
    msg = {"jsonrpc": "2.0", "id": 1, "method": "tools/call",
           "params": {"name": name, "arguments": args}}
    mcp.stdin.write(json.dumps(msg) + "\n")
    mcp.stdin.flush()
    if pending:
        pending()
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
    import AppKit
    import plistlib
    bundle = root.parent / "NativeTest.app/Contents"
    binary = bundle / "MacOS/NativeTest"
    binary.parent.mkdir(parents=True)
    (bundle/"Info.plist").write_bytes(plistlib.dumps({
        "CFBundleExecutable": "NativeTest", "CFBundleIdentifier": "test.fixture.NativeTest",
        "CFBundleName": "NativeTest", "CFBundlePackageType": "APPL", "CFBundleVersion": "1"
    }))
    subprocess.run(["swiftc", "tests/e2e/MacFixture.swift", "-o", binary], check=True)
    subprocess.run(["codesign", "--force", "--sign", "-", bundle.parent], check=True)
    # Start the panel before the fixture, then verify the exact frontmost PID.
    call("list_windows")
    fixture = subprocess.Popen([binary])
else:
    fixture = subprocess.Popen(["/usr/bin/python3", "-c", """
import gi
gi.require_version('Gtk','3.0')
from gi.repository import Gtk
w=Gtk.Window(title='NativeTest')
b=Gtk.Button(label='Exercise')
b.connect('clicked', lambda _: b.set_label('Observed'))
box=Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
entry=Gtk.Entry()
entry.get_accessible().set_name('Example name')
box.add(entry)
box.add(b)
w.add(box)
w.show_all()
w.present()
Gtk.main()
"""])


def mode(value):
    # Test installation only. No live profile, approval or consent changes.
    subprocess.run([exe, "mode", "set", value, "default"], check=True)


def withdraw_review():
    # Do not click or approve anything. Require a real on-screen review, then
    # downgrade the isolated installation while the request is pending.
    import select
    if mac:
        # Only the request worker can present this review. Exclude the separate
        # --overlay process and any unrelated windows, regardless of title.
        worker = int(subprocess.check_output(["pgrep", "-P", str(mcp.pid), "-f", r"companion\.py$"]))
    for _ in range(120):
        if select.select([mcp.stdout], [], [], 0)[0]:
            raise AssertionError("Request ended before review: " + mcp.stdout.readline()[:300])
        if mac:
            windows = Quartz.CGWindowListCopyWindowInfo(Quartz.kCGWindowListOptionOnScreenOnly, 0)
            visible = any(w.get("kCGWindowOwnerPID") == worker
                          and w["kCGWindowBounds"]["Width"] > 90
                          and w["kCGWindowBounds"]["Height"] > 45
                          and w.get("kCGWindowAlpha", 0) > 0 for w in windows)
        else:
            visible = subprocess.run(["xdotool", "search", "--onlyvisible", "--name", "Copilot"],
                                     capture_output=True).returncode == 0
        if visible:
            mode("passenger")
            return
        time.sleep(.15)
    raise AssertionError("No visible Copilot review")


def observe():
    if mac:
        front = AppKit.NSWorkspace.sharedWorkspace().frontmostApplication()
        assert front.processIdentifier() == fixture.pid, "native fixture must be frontmost"
        print("AppKit fixture is frontmost")
        app = ax.AXUIElementCreateApplication(fixture.pid)
        for name in ["AXFrontmost", "AXFocusedWindow", "AXWindows"]:
            code, result = ax.AXUIElementCopyAttributeValue(app, name, None)
            print("Fixture", name, code, bool(result))
        code, _ = ax.AXUIElementCopyAttributeValue(ax.AXUIElementCreateSystemWide(), "AXFocusedApplication", None)
        print("System focus status", code)
    text, r = call("list_windows")
    if mac and r["isError"]:
        front = AppKit.NSWorkspace.sharedWorkspace().frontmostApplication()
        print("Fixture still active", front.processIdentifier() == fixture.pid)
        report = root/"state/overlay.json"
        if report.exists():
            print("Owner bar visible", json.loads(report.read_text())["visible"])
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
    if not mac or Quartz.CGPreflightScreenCaptureAccess():
        mode("copilot")
        args = observe()
        text, r = call("desktop_action", pending=withdraw_review, **args)
        assert r["isError"] and "mode_changed" in text, text
        time.sleep(.6)
        if mac:
            # The withdrawn panel can leave Finder in front. Activate only
            # the disposable fixture after cancellation, like an owner
            # returning to the test app. Never target the displaced window.
            assert fixture.poll() is None
            native = AppKit.NSRunningApplication.runningApplicationWithProcessIdentifier_(fixture.pid)
            native.activateWithOptions_(AppKit.NSApplicationActivateIgnoringOtherApps)
            import Foundation
            for _ in range(50):
                Foundation.NSRunLoop.currentRunLoop().runUntilDate_(
                    Foundation.NSDate.dateWithTimeIntervalSinceNow_(.1))
                code, active = ax.AXUIElementCopyAttributeValue(
                    ax.AXUIElementCreateApplication(fixture.pid), "AXFrontmost", None)
                if code == 0 and active and native.isActive():
                    break
            else:
                raise AssertionError("Native fixture did not regain focus after cancellation")
        args = observe()  # The original button is unchanged.
        print("Visible Copilot review withdrawn by Passenger before dispatch")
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
    text, r = call("list_windows")
    assert not r["isError"], text
    window = json.loads(text)["windows"][0]
    assert window["pid"] == fixture.pid and window["title"] == "NativeTest"
    token = window["window"]
    text, r = call("get_window_state", window=token)
    assert not r["isError"], text
    field, = [e for e in json.loads(text)["elements"] if e["action"] == "set_value"]
    text, r = call("desktop_action", window=token, element=field["element"],
                   action="set_value", value="Sample")
    assert not r["isError"], text
    text, r = call("get_window_state", window=token)
    assert not r["isError"], text
    assert any(e["action"] == "set_value" and e["value"] == "Sample"
               for e in json.loads(text)["elements"])
    print("Verified native plain text replacement and readback")
    subprocess.run([exe, "config", "set", "protected-apps", "NativeTest"], check=True)
    text, r = call("list_windows")
    assert r["isError"] and "protected_window" in text, text
    print("Updated protected application list enforced on open client")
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
