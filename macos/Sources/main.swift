import AppKit

MainActor.assumeIsolated {
    let app = NSApplication.shared
    app.setActivationPolicy(.accessory)
    if CommandLine.arguments.contains("--selftest") {
        exit(SelfTest.run())
    }
    let delegate = AppDelegate()
    app.delegate = delegate
    app.run()
}
