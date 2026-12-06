// Hotkey, susunan toolbar, dan jendela Pengaturan.
import AppKit
import Carbon.HIToolbox
import ServiceManagement

struct Hotkey: Equatable {
    var keyCode: UInt32
    var modifiers: UInt32 // bendera Carbon
    var label: String

    static let none = Hotkey(keyCode: 0, modifiers: 0, label: "(nonaktif)")
    var isNone: Bool { label == Hotkey.none.label }

    static let defaultCapture = Hotkey(keyCode: UInt32(kVK_ANSI_X), modifiers: UInt32(controlKey | optionKey), label: "⌃⌥X")
    static let defaultCaptureRegion = Hotkey(keyCode: UInt32(kVK_ANSI_C), modifiers: UInt32(controlKey | optionKey), label: "⌃⌥C")
    static let defaultOcr = Hotkey(keyCode: UInt32(kVK_Space), modifiers: UInt32(controlKey | optionKey), label: "⌃⌥Space")
    static let defaultClipboard = Hotkey(keyCode: UInt32(kVK_ANSI_V), modifiers: UInt32(controlKey | optionKey), label: "⌃⌥V")

    // Huruf biasa tanpa ⌘/⌃/⌥ ditolak agar tidak membajak pengetikan.
    static func from(_ e: NSEvent) -> Hotkey? {
        let flags = e.modifierFlags
        var mods: UInt32 = 0
        var text = ""
        if flags.contains(.control) { mods |= UInt32(controlKey); text += "⌃" }
        if flags.contains(.option) { mods |= UInt32(optionKey); text += "⌥" }
        if flags.contains(.shift) { mods |= UInt32(shiftKey); text += "⇧" }
        if flags.contains(.command) { mods |= UInt32(cmdKey); text += "⌘" }
        let functionKeys: [Int: String] = [kVK_F1: "F1", kVK_F2: "F2", kVK_F3: "F3", kVK_F4: "F4", kVK_F5: "F5", kVK_F6: "F6",
            kVK_F7: "F7", kVK_F8: "F8", kVK_F9: "F9", kVK_F10: "F10", kVK_F11: "F11", kVK_F12: "F12", kVK_F13: "F13"]
        let name: String
        if let f = functionKeys[Int(e.keyCode)] {
            name = f
        } else {
            if mods & UInt32(controlKey | optionKey | cmdKey) == 0 { return nil }
            if Int(e.keyCode) == kVK_Space { name = "Space" }
            else if let c = e.charactersIgnoringModifiers, !c.isEmpty { name = c.uppercased() }
            else { return nil }
        }
        return Hotkey(keyCode: UInt32(e.keyCode), modifiers: mods, label: text + name)
    }
}

enum Prefs {
    static let store = UserDefaults.standard

    static func hotkey(_ name: String, _ fallback: Hotkey) -> Hotkey {
        guard let d = store.dictionary(forKey: "hotkey." + name),
              let code = d["code"] as? Int, let mods = d["mods"] as? Int, let label = d["label"] as? String else { return fallback }
        return Hotkey(keyCode: UInt32(code), modifiers: UInt32(mods), label: label)
    }

    static func setHotkey(_ name: String, _ h: Hotkey) {
        store.set(["code": Int(h.keyCode), "mods": Int(h.modifiers), "label": h.label] as [String: Any], forKey: "hotkey." + name)
    }

    // Susunan tombol (posisi -> nomor tombol). Hanya dipakai kalau berisi tiap tombol tepat satu kali.
    static func order(_ name: String, count: Int) -> [Int] {
        let identity = Array(0..<count)
        guard let a = store.array(forKey: "order." + name) as? [Int], a.sorted() == identity else { return identity }
        return a
    }

    static func setOrder(_ name: String, _ a: [Int]) { store.set(a, forKey: "order." + name) }

    static func offset(_ name: String) -> CGPoint {
        CGPoint(x: store.double(forKey: "offset." + name + ".x"), y: store.double(forKey: "offset." + name + ".y"))
    }

    static func setOffset(_ name: String, _ p: CGPoint) {
        store.set(Double(p.x), forKey: "offset." + name + ".x")
        store.set(Double(p.y), forKey: "offset." + name + ".y")
    }
}

// Tombol yang merekam kombinasi yang ditekan.
final class HotkeyButton: NSButton {
    var value: Hotkey { didSet { title = value.label } }
    private var monitor: Any?

    init(_ value: Hotkey) {
        self.value = value
        super.init(frame: .zero)
        title = value.label
        bezelStyle = .rounded
        target = self
        action = #selector(record)
        widthAnchor.constraint(equalToConstant: 170).isActive = true
    }

    required init?(coder: NSCoder) { fatalError() }

    @objc private func record() {
        stop()
        title = "Tekan kombinasi…"
        monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] e in
            guard let self else { return e }
            if Int(e.keyCode) == kVK_Escape { self.title = self.value.label; self.stop() }
            else if Int(e.keyCode) == kVK_Delete { self.value = .none; self.stop() }
            else if let h = Hotkey.from(e) { self.value = h; self.stop() }
            return nil
        }
    }

    func stop() {
        if let m = monitor { NSEvent.removeMonitor(m) }
        monitor = nil
    }
}

@MainActor
final class SettingsController: NSObject, NSWindowDelegate {
    private var window: NSWindow!
    private let capture = HotkeyButton(Prefs.hotkey("capture", .defaultCapture))
    private let captureRegion = HotkeyButton(Prefs.hotkey("captureregion", .defaultCaptureRegion))
    private let ocr = HotkeyButton(Prefs.hotkey("ocr", .defaultOcr))
    private let clipboard = HotkeyButton(Prefs.hotkey("clipboard", .defaultClipboard))
    private let login = NSButton(checkboxWithTitle: "Jalankan saat login", target: nil, action: nil)
    var onClose: (() -> Void)?

    override init() {
        super.init()
        login.state = SMAppService.mainApp.status == .enabled ? .on : .off
        let rows: [[NSView]] = [
            [NSTextField(labelWithString: "Capture region (ke clipboard)"), captureRegion],
            [NSTextField(labelWithString: "Capture & pin"), capture],
            [NSTextField(labelWithString: "OCR area"), ocr],
            [NSTextField(labelWithString: "Pin dari clipboard"), clipboard],
        ]
        let grid = NSGridView(views: rows)
        grid.rowSpacing = 8
        grid.columnSpacing = 12
        let help = NSTextField(labelWithString: "Klik tombol lalu tekan kombinasi baru. Delete = nonaktifkan.")
        help.textColor = .secondaryLabelColor
        let save = NSButton(title: "Simpan", target: self, action: #selector(apply))
        save.keyEquivalent = "\r"
        let reset = NSButton(title: "Default", target: self, action: #selector(restore))
        let buttons = NSStackView(views: [reset, save])
        let stack = NSStackView(views: [grid, help, login, buttons])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 12
        stack.edgeInsets = NSEdgeInsets(top: 18, left: 18, bottom: 18, right: 18)
        window = NSWindow(contentRect: .zero, styleMask: [.titled, .closable], backing: .buffered, defer: false)
        window.title = "Pengaturan Pin to Screen"
        window.contentView = stack
        window.setContentSize(stack.fittingSize)
        window.isReleasedWhenClosed = false
        window.level = .floating
        window.delegate = self
        window.center()
    }

    func show() {
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
    }

    @objc private func restore() {
        capture.value = .defaultCapture
        captureRegion.value = .defaultCaptureRegion
        ocr.value = .defaultOcr
        clipboard.value = .defaultClipboard
    }

    @objc private func apply() {
        let keys = [capture.value, captureRegion.value, ocr.value, clipboard.value].filter { !$0.isNone }
        for (i, k) in keys.enumerated() where keys.dropFirst(i + 1).contains(k) {
            alert("Dua fungsi memakai hotkey yang sama: " + k.label)
            return
        }
        Prefs.setHotkey("capture", capture.value)
        Prefs.setHotkey("captureregion", captureRegion.value)
        Prefs.setHotkey("ocr", ocr.value)
        Prefs.setHotkey("clipboard", clipboard.value)
        do {
            let enabled = SMAppService.mainApp.status == .enabled
            if login.state == .on && !enabled { try SMAppService.mainApp.register() }
            if login.state == .off && enabled { try SMAppService.mainApp.unregister() }
        } catch {
            alert("Gagal mengatur jalankan saat login: " + error.localizedDescription)
        }
        window.close()
    }

    private func alert(_ text: String) {
        let a = NSAlert()
        a.messageText = text
        a.runModal()
    }

    func windowWillClose(_ notification: Notification) {
        [capture, captureRegion, ocr, clipboard].forEach { $0.stop() }
        onClose?()
    }
}
