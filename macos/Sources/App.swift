// PinToScreen untuk macOS: ikon menu bar, hotkey global, capture, dan OCR.
import AppKit
import Carbon.HIToolbox
import ScreenCaptureKit
import UniformTypeIdentifiers
import Vision

@MainActor
enum Images {
    static func png(_ image: CGImage) -> Data? { NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:]) }

    static func copy(_ image: CGImage) {
        guard let data = png(image) else { return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setData(data, forType: .png)
    }

    static func copyText(_ text: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
    }

    static func save(_ image: CGImage) {
        let panel = NSSavePanel()
        let f = DateFormatter()
        f.dateFormat = "yyyy-MM-dd_HH-mm-ss"
        panel.nameFieldStringValue = "Screenshot_" + f.string(from: Date()) + ".png"
        panel.allowedContentTypes = [.png, .jpeg]
        panel.level = .modalPanel
        NSApp.activate(ignoringOtherApps: true)
        if panel.runModal() != .OK { return }
        guard let url = panel.url else { return }
        let jpeg = ["jpg", "jpeg"].contains(url.pathExtension.lowercased())
        let data = jpeg ? NSBitmapImageRep(cgImage: image).representation(using: .jpeg, properties: [.compressionFactor: 0.92]) : png(image)
        do { try data?.write(to: url) } catch { notify("Gagal menyimpan", error.localizedDescription) }
    }

    static func notify(_ title: String, _ text: String) {
        NSApp.activate(ignoringOtherApps: true)
        let a = NSAlert()
        a.messageText = title
        a.informativeText = text
        a.runModal()
    }
}

// OCR memakai Vision bawaan macOS, berjalan lokal tanpa internet.
enum Ocr {
    static func recognize(_ image: CGImage) throws -> String {
        let request = VNRecognizeTextRequest()
        request.recognitionLevel = .accurate
        request.automaticallyDetectsLanguage = true
        try VNImageRequestHandler(cgImage: image, options: [:]).perform([request])
        return (request.results ?? []).compactMap { $0.topCandidates(1).first?.string }.joined(separator: "\n")
    }
}

@MainActor
final class OcrWindow: NSObject {
    private static var open: [NSWindow] = []

    static func show(_ text: String) {
        let window = NSWindow(contentRect: CGRect(x: 0, y: 0, width: 480, height: 300), styleMask: [.titled, .closable, .resizable],
                              backing: .buffered, defer: false)
        window.title = "Hasil OCR (sudah disalin ke clipboard)"
        window.isReleasedWhenClosed = false
        window.level = .floating
        let scroll = NSTextView.scrollableTextView()
        if let view = scroll.documentView as? NSTextView {
            view.string = text
            view.font = .systemFont(ofSize: 13)
            view.isRichText = false
        }
        window.contentView = scroll
        window.center()
        open = open.filter { $0.isVisible } + [window]
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
    }
}

final class HotkeyCenter {
    private var refs: [EventHotKeyRef] = []
    var onPress: ((UInt32) -> Void)?

    init() {
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, event, userData in
            var id = EventHotKeyID()
            GetEventParameter(event, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID), nil,
                              MemoryLayout<EventHotKeyID>.size, nil, &id)
            let center = Unmanaged<HotkeyCenter>.fromOpaque(userData!).takeUnretainedValue()
            let number = id.id
            DispatchQueue.main.async { center.onPress?(number) }
            return noErr
        }, 1, &spec, Unmanaged.passUnretained(self).toOpaque(), nil)
    }

    func register(_ key: Hotkey, id: UInt32) -> Bool {
        if key.isNone { return true }
        var ref: EventHotKeyRef?
        let status = RegisterEventHotKey(key.keyCode, key.modifiers, EventHotKeyID(signature: OSType(0x50325343), id: id),
                                         GetApplicationEventTarget(), 0, &ref)
        guard status == noErr, let r = ref else { return false }
        refs.append(r)
        return true
    }

    func unregisterAll() {
        refs.forEach { UnregisterEventHotKey($0) }
        refs.removeAll()
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private var statusItem: NSStatusItem!
    private let hotkeys = HotkeyCenter()
    private var session: CaptureSession?
    private var settings: SettingsController?
    private var capturing = false

    func applicationDidFinishLaunching(_ notification: Notification) {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        statusItem.button?.image = NSImage(systemSymbolName: "pin.fill", accessibilityDescription: "Pin to Screen")
        buildEditMenu()
        hotkeys.onPress = { [weak self] id in
            guard let self else { return }
            if id == 1 { self.captureArea() } else if id == 2 { self.ocrArea() } else { self.pinClipboard() }
        }
        let failed = registerHotkeys()
        if !failed.isEmpty { Images.notify("Hotkey bentrok", failed.joined(separator: ", ") + " sudah dipakai. Ganti di Pengaturan.") }
        if !CGPreflightScreenCaptureAccess() { _ = CGRequestScreenCaptureAccess() }
    }

    // Menu tersembunyi agar ⌘C/⌘V/⌘A bekerja di jendela teks aplikasi menu bar.
    private func buildEditMenu() {
        let main = NSMenu()
        let holder = NSMenuItem()
        let edit = NSMenu(title: "Edit")
        edit.addItem(withTitle: "Cut", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        edit.addItem(withTitle: "Copy", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        edit.addItem(withTitle: "Select All", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        edit.addItem(withTitle: "Close", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        holder.submenu = edit
        main.addItem(holder)
        NSApp.mainMenu = main
    }

    @discardableResult
    private func registerHotkeys() -> [String] {
        hotkeys.unregisterAll()
        let list: [(String, Hotkey, Selector)] = [
            ("Capture area", Prefs.hotkey("capture", .defaultCapture), #selector(captureArea)),
            ("OCR area", Prefs.hotkey("ocr", .defaultOcr), #selector(ocrArea)),
            ("Pin dari clipboard", Prefs.hotkey("clipboard", .defaultClipboard), #selector(pinClipboard)),
        ]
        let menu = NSMenu()
        var failed: [String] = []
        for (i, (title, key, action)) in list.enumerated() {
            let ok = hotkeys.register(key, id: UInt32(i + 1))
            if !ok { failed.append(title + " (" + key.label + ")") }
            let item = NSMenuItem(title: ok && !key.isNone ? "\(title)   \(key.label)" : title, action: action, keyEquivalent: "")
            item.target = self
            menu.addItem(item)
        }
        menu.addItem(.separator())
        for (title, action) in [("Tutup semua pin", #selector(closePins)), ("Pengaturan…", #selector(showSettings)), ("Keluar", #selector(quit))] {
            let item = NSMenuItem(title: title, action: action, keyEquivalent: "")
            item.target = self
            menu.addItem(item)
        }
        statusItem.menu = menu
        return failed
    }

    @objc private func captureArea() { startCapture(ocr: false) }
    @objc private func ocrArea() { startCapture(ocr: true) }
    @objc private func closePins() { Pins.closeAll() }
    @objc private func quit() { NSApp.terminate(nil) }

    @objc private func showSettings() {
        hotkeys.unregisterAll() // agar kombinasi tombol bisa ditangkap
        let controller = SettingsController()
        controller.onClose = { [weak self] in
            guard let self else { return }
            let failed = self.registerHotkeys()
            self.settings = nil
            if !failed.isEmpty { Images.notify("Hotkey bentrok", failed.joined(separator: ", ")) }
        }
        settings = controller
        controller.show()
    }

    private func startCapture(ocr: Bool) {
        if capturing || settings != nil { return }
        if !CGPreflightScreenCaptureAccess() {
            _ = CGRequestScreenCaptureAccess()
            Images.notify("Perlu izin Perekaman Layar",
                "Buka System Settings > Privacy & Security > Screen & System Audio Recording, aktifkan PinToScreen, lalu buka ulang aplikasinya.")
            return
        }
        capturing = true
        Task { @MainActor in
            do {
                let captures = try await Self.shoot()
                let session = CaptureSession(captures: captures, ocrMode: ocr)
                session.onDone = { [weak self] action, image, rect in
                    DispatchQueue.main.async {
                        self?.session = nil
                        self?.capturing = false
                        if let image { self?.handle(action, image, rect) }
                    }
                }
                self.session = session
                session.show()
            } catch {
                self.capturing = false
                Images.notify("Gagal mengambil layar", error.localizedDescription)
            }
        }
    }

    @MainActor
    private static func shoot() async throws -> [(NSScreen, CGImage)] {
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        var result: [(NSScreen, CGImage)] = []
        for screen in NSScreen.screens {
            guard let number = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber,
                  let display = content.displays.first(where: { $0.displayID == number.uint32Value }) else { continue }
            let config = SCStreamConfiguration()
            config.width = Int(screen.frame.width * screen.backingScaleFactor)
            config.height = Int(screen.frame.height * screen.backingScaleFactor)
            config.showsCursor = false
            let filter = SCContentFilter(display: display, excludingWindows: [])
            result.append((screen, try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)))
        }
        return result
    }

    private func handle(_ action: SelectionAction, _ image: CGImage, _ rect: CGRect) {
        switch action {
        case .pin: Pins.add(image, frame: rect)
        case .copy: Images.copy(image)
        case .save: Images.save(image)
        case .ocr:
            do {
                let text = try Ocr.recognize(image)
                if text.isEmpty { Images.notify("OCR", "Tidak ada teks yang terbaca."); return }
                Images.copyText(text)
                OcrWindow.show(text)
            } catch {
                Images.notify("OCR gagal", error.localizedDescription)
            }
        case .cancel: break
        }
    }

    @objc private func pinClipboard() {
        guard let picture = NSImage(pasteboard: NSPasteboard.general),
              let image = picture.cgImage(forProposedRect: nil, context: nil, hints: nil) else {
            Images.notify("Pin to Screen", "Clipboard tidak berisi gambar.")
            return
        }
        let screen = NSScreen.screens.first { $0.frame.contains(NSEvent.mouseLocation) } ?? NSScreen.screens[0]
        let size = CGSize(width: CGFloat(image.width) / screen.backingScaleFactor, height: CGFloat(image.height) / screen.backingScaleFactor)
        let area = screen.visibleFrame
        Pins.add(image, frame: CGRect(x: area.midX - size.width / 2, y: area.midY - size.height / 2, width: size.width, height: size.height))
    }
}
