"""Pure policy tests, separate from the graphical fixtures."""
import io
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src"))
import companion as c


class Driver:
    count = 0

    def active(self):
        return (8, 12, "Editor", "Draft", "/bin/editor"), "frame"

    def describe(self, node):
        return "button", "Exercise", "", "invoke", []

    def dispatch(self, *args):
        self.count += 1
        return True


class Policy(unittest.TestCase):
    def setUp(self):
        self.driver = Driver()
        self.worker = c.Worker(self.driver)
        self.settings = {
            "keebzy.json": {},
            "control.json": {"state": "running", "changed_ms": 1},
            "overlay.json": {"visible": True, "colors": {"a": 1}, "heartbeat_ms": c.now()},
            "modes.json": {"revision": "one"},
        }
        self.enterContext(patch.object(c, "read", lambda p, default=None: self.settings[p.name]))
        self.enterContext(patch.object(c, "send"))
        self.enterContext(patch.object(sys, "stdin", io.StringIO("continue\n")))
        self.req = dict(epoch=1, modeKey="a", modeRevision="one", mode="copilot", client="Test")
        win = self.call("list_windows")["windows"][0]["window"]
        el = self.call("get_window_state", window=win)["elements"][0]["element"]
        self.args = dict(window=win, element=el, action="invoke")

    def call(self, op, **args):
        return self.worker.call(dict(self.req, op=op, args=args))

    def refused(self):
        with self.assertRaises(c.Refused):
            self.call("desktop_action", **self.args)
        self.assertEqual(self.driver.count, 0)

    def test_review_denial_consumes_observation(self):
        with patch.object(c, "review", return_value=False) as dialog:
            self.refused()
            self.refused()
            dialog.assert_called_once()

    def test_stop_during_review(self):
        def stop(*_):
            self.settings["control.json"]["state"] = "stopped"
            return True
        with patch.object(c, "review", stop):
            self.refused()

    def test_policy_change_before_dispatch(self):
        self.req["mode"] = "copilot"
        with patch.object(c, "review", return_value=True):
            self.settings["modes.json"]["revision"] = "two"
            self.refused()

    def test_hidden_surface(self):
        self.settings["overlay.json"]["visible"] = False
        with patch.object(c, "review", return_value=True):
            self.refused()

    def test_revoked_application(self):
        self.settings["keebzy.json"]["protected_apps"] = ["Editor"]
        self.refused()

    def test_denied_mac_without_querying_apps(self):
        driver = object.__new__(c.Mac)
        driver.ax = type("Permission", (), {"AXIsProcessTrusted": lambda: False})
        driver.q = type("Permission", (), {"CGPreflightScreenCaptureAccess": lambda: False})
        with self.assertRaisesRegex(c.Refused, "Accessibility"):
            driver.active()
        with self.assertRaisesRegex(c.Refused, "Screen Recording"):
            driver.capture(None)

    def test_capture_rechecks_observed_target(self):
        for backend in (c.Mac, c.Linux):
            driver = object.__new__(backend)
            driver.q = type("Permission", (), {"CGPreflightScreenCaptureAccess": lambda: True})
            driver.active = lambda: ((9, 13, "Other", "Other", "/bin/other"), "other")
            with self.assertRaisesRegex(c.Refused, "stale_window"):
                driver.capture(self.driver.active())

    def test_protected_names(self):
        for name in ("Chrome", "SecurityAgent", "System Settings", "Bitwarden", "polkit"):
            self.assertFalse(c.eligible(name, "Title", "/bin/app", []))


if __name__ == "__main__":
    unittest.main()
