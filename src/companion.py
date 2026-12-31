"""Keebzy Unix companion. One locked owner window, one stdio worker per client."""
import base64
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import sys
import tempfile
import time
import stat

MAC = sys.platform == "darwin"
STATE = Path("state")


def now():
    return time.time_ns() // 1_000_000


def read(path, default=None):
    try:
        return json.loads(path.read_bytes())
    except FileNotFoundError:
        return default


def publish(path, value):
    with tempfile.NamedTemporaryFile(dir=STATE, delete=False, mode="w") as tmp:
        json.dump(value, tmp)
    os.replace(tmp.name, path)


def stop():
    publish(STATE / "control.json", {"state": "stopped", "changed_ms": now(), "by": "owner"})


def x11():
    return (os.getenv("DISPLAY") and not os.getenv("WAYLAND_DISPLAY")
            and os.getenv("XDG_SESSION_TYPE", "x11") == "x11")


def keyboard():
    if MAC:
        import Quartz as q
        return lambda: q.CGEventSourceKeyState(q.kCGEventSourceStateCombinedSessionState, 53)
    if x11():
        from Xlib.display import Display
        display = Display()
        key = display.keysym_to_keycode(0xff1b)
        return lambda: display.query_keymap()[key // 8] & (1 << (key % 8))
    return lambda: False  # Wayland browser only. Local Escape and the extension remain available.


def overlay():
    import fcntl
    from PySide6.QtCore import Qt, QTimer, QPoint
    from PySide6.QtGui import QShortcut
    from PySide6.QtWidgets import QApplication, QWidget, QLabel, QPushButton, QHBoxLayout
    lock = (STATE / "overlay.lock").open("a")
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        return
    if MAC:
        import AppKit
        AppKit.NSApplication.sharedApplication().setActivationPolicy_(AppKit.NSApplicationActivationPolicyAccessory)
    app = QApplication([])
    require(app.platformName() in (("cocoa",) if MAC else ("xcb", "wayland", "wayland-egl")),
            "interactive display required")
    app.setApplicationName("Keebzy")
    panel = QWidget(None, Qt.Tool | Qt.WindowStaysOnTopHint | Qt.FramelessWindowHint | Qt.WindowDoesNotAcceptFocus)
    if MAC:
        # Qt tool windows normally disappear when another app gains focus.
        panel.setAttribute(Qt.WA_MacAlwaysShowToolWindow)
    panel.setAttribute(Qt.WA_ShowWithoutActivating)
    panel.setWindowTitle("Keebzy owner controls")
    panel.setStyleSheet("QWidget{background:#192238;color:white;font-size:14px;}"
                        "QPushButton{background:#b02d47;padding:8px;border-radius:5px;}")
    row = QHBoxLayout(panel)
    label = QLabel("Keebzy")
    label.setTextFormat(Qt.PlainText)
    row.addWidget(label)
    button = QPushButton("Stop  Esc")
    button.clicked.connect(stop)
    row.addWidget(button)
    QShortcut("Escape", panel, activated=stop)
    escape = keyboard()
    panel.move(app.primaryScreen().availableGeometry().topLeft() + QPoint(20, 12))
    panel.show()
    if MAC:
        for window in AppKit.NSApplication.sharedApplication().windows():
            if window.title() == panel.windowTitle():
                window.setHidesOnDeactivate_(False)
                window.setCanHide_(False)
                window.orderFrontRegardless()
    path = STATE / "overlay.json"

    def update():
        try:
            lanes = []
            running = False
            for p in (STATE / "activity").glob("*.json"):
                try:
                    os.kill(int(p.stem), 0)
                except ProcessLookupError:
                    continue
                doc = read(p)
                if doc:
                    running = True
                    lanes.extend(doc["agents"])
            if not running or (STATE / "overlay.shutdown").exists():
                app.quit()
                return
            # A hidden or clipped lane must never acknowledge a write.
            modes = read(STATE / "modes.json", {"default": "copilot"})
            lines = []
            for lane in lanes:
                fallback = modes.get("integrations", {}).get(lane["modeIntegration"], modes["default"])
                mode = modes.get("sessions", {}).get(lane["modeKey"], fallback)
                lines.append("   ·   ".join(["Keebzy", mode.title(), lane["label"][:32], lane["action"]]))
            if read(STATE / "control.json", {}).get("state") == "stopped":
                lines = ["Keebzy   ·   Stopped"]
            label.setText("\n".join(lines) or "Keebzy   ·   Ready")
            panel.adjustSize()
            visible = (panel.isVisible() and not panel.isMinimized()
                       and panel.windowHandle().isExposed() and button.isVisible()
                       and panel.screen().availableGeometry().contains(panel.geometry()))
            publish(path, {"pid": os.getpid(), "visible": visible, "heartbeat_ms": now(),
                           "colors": {a["modeKey"]: i for i, a in enumerate(lanes)},
                           "hexColors": {a["modeKey"]: a["color"] for a in lanes}})
        except Exception:
            app.quit()

    def check_escape():
        try:
            if escape() and read(STATE / "control.json", {}).get("state") != "stopped":
                stop()
        except Exception:
            app.quit()

    keys = QTimer()
    keys.timeout.connect(check_escape)
    keys.start(15)
    timer = QTimer()
    timer.timeout.connect(update)
    timer.start(70)
    app.exec()
    path.unlink(missing_ok=True)


class Refused(Exception):
    pass


def require(condition, why):
    if not condition:
        raise Refused(why)


BLOCK = re.compile(
    r"keebzy|1password|keepass|bitwarden|dashlane|nordpass|roboform|proton.?pass|"
    r"lastpass|keeper|enpass|password|passcode|keychain|securityagent|authentication|"
    r"settings|system preferences|authorization|loginwindow|login window|polkit|"
    r"permission|screen.?lock|pinentry|sudo|credential|chrome|chromium|firefox|safari|"
    r"brave|msedge|microsoft edge|opera|vivaldi|webview", re.I)


def eligible(app, title, binary, protected):
    names = [app, title, binary]
    return (all(names) and not any(BLOCK.search(s) for s in names)
            and not any(p.casefold() in s.casefold() for p in protected for s in names))


class Linux:
    def __init__(self):
        require(x11() and re.fullmatch(r":\d+(?:\.\d+)?", os.getenv("DISPLAY", "")), "desktop_unavailable: needs a local X11 session, not Wayland")
        import pyatspi
        from Xlib.display import Display
        self.api = pyatspi
        self.display = Display()

    def active(self):
        def prop(window, name):
            p = window.get_full_property(self.display.intern_atom(name), 0)
            require(p is not None, "desktop_unavailable: X11 window manager required")
            return p.value[0]
        xid = prop(self.display.screen().root, "_NET_ACTIVE_WINDOW")
        require(xid, "no_active_window")
        win = self.display.create_resource_object("window", xid)
        pid = prop(win, "_NET_WM_PID")
        binary = os.readlink(f"/proc/{pid}/exe")
        require(os.stat(f"/proc/{pid}").st_uid == os.getuid() and
                not os.stat(binary).st_mode & (stat.S_ISUID | stat.S_ISGID), "protected_window")
        title = win.get_wm_name()
        frames = []
        for app in self.api.Registry.getDesktop(0):
            if app.get_process_id() != pid:
                continue
            for node in app:
                if (node.getRole() == self.api.ROLE_FRAME and node.name == title
                        and node.getState().contains(self.api.STATE_ACTIVE)):
                    frames.append((app.name, node))
        require(len(frames) == 1, "desktop_unavailable: need one active AT-SPI frame")
        name, node = frames[0]
        self.win = win
        return (int(pid), int(xid), name, title, binary), node

    def describe(self, node):
        api = self.api
        role = node.getRole()
        require(role not in (api.ROLE_PASSWORD_TEXT, api.ROLE_DIALOG, api.ROLE_ALERT,
                             api.ROLE_DOCUMENT_WEB), "protected_window")
        state = node.getState()
        name = node.name or ""
        visible = state.contains(api.STATE_SHOWING)
        action = None
        if visible and state.contains(api.STATE_ENABLED):
            if role == api.ROLE_PUSH_BUTTON and name:
                action = "invoke"
            elif role == api.ROLE_TEXT and state.contains(api.STATE_EDITABLE):
                action = "set_value"
        value = node.queryText().getText(0, 512) if visible and role == api.ROLE_TEXT else ""
        return node.getRoleName(), name, value, action, node

    def dispatch(self, node, action, value):
        if action == "set_value":
            return node.queryEditableText().setTextContents(value)
        actions = node.queryAction()
        require(actions.nActions == 1 and actions.getName(0).lower() in ("click", "press", "activate"),
                "unsupported_button")
        return actions.doAction(0)

    def capture(self, target):
        require(self.active() == target, "stale_window")
        from Xlib import X
        from PySide6.QtGui import QImage
        from PySide6.QtCore import QBuffer, QIODevice
        g = self.win.get_geometry()
        require(g.depth == 24 and g.width * g.height <= 8_000_000, "unsupported_window_format")
        data = self.win.get_image(0, 0, g.width, g.height, X.ZPixmap, 0xffffffff)
        require(len(data.data) == 4 * g.width * g.height, "unsupported_window_format")
        image = QImage(data.data, g.width, g.height, QImage.Format_RGB32)
        buf = QBuffer()
        buf.open(QIODevice.WriteOnly)
        require(image.save(buf, "PNG"), "capture_failed")
        return bytes(buf.data())


class Mac:
    def __init__(self):
        import ApplicationServices as ax
        import AppKit
        import Quartz
        import Foundation
        self.ax, self.kit, self.q, self.foundation = ax, AppKit, Quartz, Foundation

    def attr(self, node, name, default=None):
        error, value = self.ax.AXUIElementCopyAttributeValue(node, name, None)
        return value if error == 0 else default

    def active(self):
        require(self.ax.AXIsProcessTrusted(), "Accessibility permission required in Privacy & Security")
        # Drain AppKit notifications before resolving the frontmost PID.
        # Cross-check that PID through Accessibility on every operation.
        self.foundation.NSRunLoop.currentRunLoop().runUntilDate_(self.foundation.NSDate.dateWithTimeIntervalSinceNow_(.01))
        app = self.kit.NSWorkspace.sharedWorkspace().frontmostApplication()
        require(app and app.executableURL(), "protected_window: unknown application")
        pid = app.processIdentifier()
        focused = self.ax.AXUIElementCreateApplication(pid)
        code, active = self.ax.AXUIElementCopyAttributeValue(focused, "AXFrontmost", None)
        require(code == 0 and active, f"desktop_unavailable: AXFrontmost ({code})")
        code, node = self.ax.AXUIElementCopyAttributeValue(focused, "AXFocusedWindow", None)
        require(code == 0 and node is not None, f"protected_window: AXFocusedWindow ({code})")
        require(self.attr(node, "AXSubrole") == "AXStandardWindow", "protected_window: standard window required")
        title = self.attr(node, "AXTitle")
        require(title and not self.attr(node, "AXModal", False), "protected_window: modal or untitled")
        return (int(pid), 0, str(app.localizedName()), str(title), str(app.executableURL().path())), node

    def describe(self, node):
        role = self.attr(node, "AXRole")
        error, subrole = self.ax.AXUIElementCopyAttributeValue(node, "AXSubrole", None)
        require(error in (0, self.ax.kAXErrorAttributeUnsupported, self.ax.kAXErrorNoValue)
                and role and role not in ("AXSheet", "AXWebArea", "AXDialog")
                and subrole not in ("AXSecureTextField", "AXDialog", "AXSystemDialog"),
                "protected_window")
        name = self.attr(node, "AXTitle") or self.attr(node, "AXDescription") or ""
        action = None
        if self.attr(node, "AXEnabled", False):
            if role == "AXButton" and name:
                action = "invoke"
            elif role == "AXTextField" and subrole in (None, "AXStandardTextField", "AXSearchField"):
                status, editable = self.ax.AXUIElementIsAttributeSettable(node, "AXValue", None)
                if status == 0 and editable:
                    action = "set_value"
        value = self.attr(node, "AXValue", "") if role in ("AXTextField", "AXStaticText") else ""
        return str(role), str(name), str(value), action, self.attr(node, "AXChildren", []) or []

    def dispatch(self, node, action, value):
        if action == "set_value":
            return self.ax.AXUIElementSetAttributeValue(node, "AXValue", value) == 0
        return self.ax.AXUIElementPerformAction(node, "AXPress") == 0

    def capture(self, target):
        q = self.q
        require(q.CGPreflightScreenCaptureAccess(), "Screen Recording permission required in Privacy & Security")
        require(self.active() == target, "stale_window")
        (pid, _, _, title, _), _ = target
        windows = q.CGWindowListCopyWindowInfo(q.kCGWindowListOptionOnScreenOnly, 0)
        ids = [w["kCGWindowNumber"] for w in windows if w.get("kCGWindowOwnerPID") == pid
               and w.get("kCGWindowName") == title and w.get("kCGWindowLayer") == 0]
        require(len(ids) == 1, "ambiguous_capture_target")
        with tempfile.TemporaryDirectory(dir=STATE) as folder:
            png = Path(folder) / "capture.png"
            subprocess.run(["/usr/sbin/screencapture", "-x", "-o", "-l", str(ids[0]), str(png)],
                           timeout=5, check=True)
            return png.read_bytes()


def send(value):
    print(json.dumps(value), flush=True)


def review(client, identity, action, name, value):
    from PySide6.QtCore import Qt
    from PySide6.QtWidgets import QApplication, QMessageBox
    if MAC:
        import AppKit
        AppKit.NSApplication.sharedApplication().setActivationPolicy_(AppKit.NSApplicationActivationPolicyAccessory)
    app = QApplication.instance() or QApplication([])
    app.setApplicationName("Keebzy")
    box = QMessageBox()
    if MAC:
        # A system sheet can lack a title and follow the inactive helper.
        # Keep the same non-activating, persistent panel as the owner bar.
        box.setOption(QMessageBox.Option.DontUseNativeDialog)
        box.setWindowFlag(Qt.Tool)
        box.setAttribute(Qt.WA_MacAlwaysShowToolWindow)
    box.setWindowFlag(Qt.WindowStaysOnTopHint)
    box.setWindowFlag(Qt.WindowDoesNotAcceptFocus)
    box.setAttribute(Qt.WA_ShowWithoutActivating)
    box.setWindowTitle("Keebzy · Copilot")
    box.setTextFormat(Qt.PlainText)
    box.setText(f"Keebzy · Copilot\n{client}\n{identity[2]} — {identity[3]}\n{action}: {name}\n{value}")
    box.setStandardButtons(QMessageBox.Yes | QMessageBox.No)
    box.setDefaultButton(QMessageBox.No)
    if MAC:
        # An application-modal exec can activate the helper and move focus
        # off the reviewed app. Wait for an explicit choice without that step.
        from PySide6.QtCore import QEventLoop
        loop = QEventLoop()
        box.finished.connect(loop.quit)
        box.show()
        for window in AppKit.NSApplication.sharedApplication().windows():
            if window.title() == box.windowTitle():
                window.setHidesOnDeactivate_(False)
                window.setCanHide_(False)
                window.orderFrontRegardless()
    send({"reviewPending": True})
    if MAC:
        if box.isVisible():
            loop.exec()
        clicked = box.clickedButton()
        return clicked is not None and clicked == box.button(QMessageBox.Yes)
    return box.exec() == QMessageBox.Yes


class Worker:
    def __init__(self, driver):
        self.driver = driver
        self.window = None
        self.controls = {}

    def active(self, request):
        identity, frame = self.driver.active()
        config = read(Path("keebzy.json"))
        protected = config.get("protected_apps") or []
        require(eligible(*identity[2:], protected), "protected_window: excluded target")
        return identity, frame

    def scan(self, frame):
        stack = [(frame, ())]
        found = {}
        while stack:
            require(len(found) < 500, "window_too_complex")
            node, path = stack.pop()
            role, name, value, action, children = self.driver.describe(node)
            found[path] = (node, role, name, value, action)
            for i, child in enumerate(children):
                require(i < 500, "window_too_complex")
                stack.append((child, path + (i,)))
        return found

    def call(self, req):
        args, op = req["args"], req["op"]
        stamp = (req["epoch"], req["modeKey"], req["modeRevision"], req["mode"])
        if op == "list_windows":
            self.controls.clear()
            self.window = None
            identity, frame = self.active(req)
            self.window = secrets.token_hex(16)
            self.target = identity, frame, stamp
            return {"windows": [{"window": self.window, "pid": identity[0], "app": identity[2],
                                 "title": identity[3], "active": True}]}
        require(self.window and args.get("window") == self.window, "observe_windows_first")

        def current():
            identity, frame = self.active(req)
            require((identity, frame, stamp) == self.target, "stale_window")
            return self.scan(frame)

        controls, self.controls = self.controls, {}
        found = current()
        if op == "get_window_state":
            self.observed = time.monotonic()
            elements = []
            for path, item in found.items():
                node, role, name, value, action = item
                token = secrets.token_hex(16)
                if action:
                    self.controls[token] = (path, item)
                elements.append({"element": token, "role": role, "name": name[:256],
                                 "value": value[:512], "action": action, "enabled": bool(action)})
            return {"window": self.window, "elements": elements}
        if op == "screenshot":
            data = self.driver.capture(self.target[:2])
            current()
            require(data.startswith(b"\x89PNG") and len(data) < 5_000_000, "capture_failed")
            return {"image": base64.b64encode(data).decode()}
        require(op == "desktop_action" and req["mode"] in ("copilot", "autopilot"), "read_only")
        require(args["element"] in controls, "stale_element")
        path, original = controls[args["element"]]
        node, role, name, _, action = original
        require(found.get(path) == original and args["action"] == action, "stale_element")
        require(args.get("expectedName", name) == name and "expectedAbsent" not in args, "target_changed")
        value = args.get("value", "")
        require(action != "set_value" or "value" in args, "value_required")
        require(not BLOCK.search(name), "protected_control")
        if req["mode"] == "copilot":
            require(review(req["client"], self.target[0], action, name, value), "owner_denied")
            time.sleep(.2)  # Give the reviewed application time to regain focus.
        require(current().get(path) == original, "stale_element")
        send({"check_peer": True})
        require(sys.stdin.readline().strip() == "continue", "controller_changed")
        require(self.active(req) == self.target[:2], "stale_window")
        control = read(STATE / "control.json", {"state": "running", "changed_ms": 0})
        report = read(STATE / "overlay.json")
        require(control["state"] == "running" and control["changed_ms"] == req["epoch"]
                and report["visible"] and req["modeKey"] in report["colors"]
                and abs(now() - report["heartbeat_ms"]) < 750, "controller_changed")
        require(read(STATE / "modes.json", {"revision": ""})["revision"] == req["modeRevision"],
                "mode_changed")
        require(time.monotonic() - self.observed < 45 and now() < args.get("deadlineMs", sys.maxsize),
                "stale_element")
        try:
            require(self.driver.dispatch(node, action, value), "uncertain")
        except Exception:
            raise Refused("uncertain_input: verify effect, never replay") from None
        return {"ok": True, "next": "Observe the window again before continuing."}


def serve():
    worker = None
    for line in sys.stdin:
        try:
            if worker is None:
                worker = Worker(Mac() if MAC else Linux())
            send(worker.call(json.loads(line)))
        except Refused as error:
            worker = None
            send({"error": str(error)})
        except Exception as error:
            worker = None
            send({"error": "desktop_unavailable: check consent, dependencies and active session ("
                  + type(error).__name__ + ")"})


if __name__ == "__main__":
    if sys.argv[1:] == ["--overlay"]:
        overlay()
    else:
        serve()
