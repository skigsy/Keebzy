import AppKit

final class Callback: NSObject, NSApplicationDelegate {
    let window = NSWindow(contentRect: NSRect(x: 220, y: 200, width: 450, height: 230),
                          styleMask: [.titled, .closable], backing: .buffered, defer: false)

    func applicationDidFinishLaunching(_ notification: Notification) {
        window.title = "NativeTest"
        let button = NSButton(title: "Exercise", target: self, action: #selector(exercise(_:)))
        button.frame = NSRect(x: 120, y: 90, width: 210, height: 44)
        window.contentView?.addSubview(button)
        let field = NSTextField(frame: NSRect(x: 120, y: 150, width: 210, height: 26))
        field.setAccessibilityLabel("Example name")
        window.contentView?.addSubview(field)
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    @objc func exercise(_ sender: NSButton) {
        sender.title = "Observed"
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
let callback = Callback()
app.delegate = callback
app.run()
