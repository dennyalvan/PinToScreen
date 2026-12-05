// Jendela pin: gambar selalu di atas dengan bayangan bawaan macOS. Klik kanan = tutup.
import AppKit
import Carbon.HIToolbox

final class PinPanel: NSPanel {
    override var canBecomeKey: Bool { true }
}

final class PinView: NSView {
    private let image: CGImage
    private let baseSize: CGSize
    private var zoom = 100
    private var minimized = false
    private var dragOffset = CGPoint.zero
    var onClose: (() -> Void)?

    init(image: CGImage, size: CGSize) {
        self.image = image
        baseSize = size
        super.init(frame: CGRect(origin: .zero, size: size))
    }

    required init?(coder: NSCoder) { fatalError() }

    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func draw(_ dirtyRect: NSRect) {
        NSImage(cgImage: image, size: bounds.size).draw(in: bounds)
        NSColor(srgbRed: 0.24, green: 0.67, blue: 0.92, alpha: 0.85).setStroke()
        NSBezierPath(rect: bounds.insetBy(dx: 0.5, dy: 0.5)).stroke()
    }

    // Ukuran berubah dengan sudut kiri-atas tetap.
    private func resize() {
        guard let w = window else { return }
        var scale = CGFloat(zoom) / 100
        if minimized { scale = min(1, 80 / max(baseSize.width, baseSize.height)) }
        let size = CGSize(width: max(1, (baseSize.width * scale).rounded()), height: max(1, (baseSize.height * scale).rounded()))
        w.setFrame(CGRect(x: w.frame.minX, y: w.frame.maxY - size.height, width: size.width, height: size.height), display: true)
        needsDisplay = true
        w.invalidateShadow()
    }

    override func mouseDown(with e: NSEvent) {
        guard let w = window else { return }
        if e.clickCount == 2 { minimized.toggle(); resize(); return }
        let m = NSEvent.mouseLocation
        dragOffset = CGPoint(x: m.x - w.frame.minX, y: m.y - w.frame.minY)
        NSCursor.closedHand.set()
    }

    override func mouseDragged(with e: NSEvent) {
        let m = NSEvent.mouseLocation
        window?.setFrameOrigin(CGPoint(x: m.x - dragOffset.x, y: m.y - dragOffset.y))
    }

    override func mouseUp(with e: NSEvent) { NSCursor.arrow.set() }
    override func rightMouseUp(with e: NSEvent) { onClose?() }
    override func otherMouseUp(with e: NSEvent) { onClose?() }

    // Scroll = zoom, ⌃ + scroll = transparansi.
    override func scrollWheel(with e: NSEvent) {
        if e.scrollingDeltaY == 0 { return }
        let dir = e.scrollingDeltaY > 0 ? 1 : -1
        if e.modifierFlags.contains(.control) {
            guard let w = window else { return }
            w.alphaValue = max(0.12, min(1, w.alphaValue + CGFloat(dir) * 0.1))
        } else if !minimized {
            zoom = max(20, min(500, zoom + dir * 5))
            resize()
        }
    }

    override func performKeyEquivalent(with e: NSEvent) -> Bool {
        if !e.modifierFlags.contains(.command) || window?.isKeyWindow != true { return false }
        if Int(e.keyCode) == kVK_ANSI_C { Images.copy(image); return true }
        if Int(e.keyCode) == kVK_ANSI_S { Images.save(image); return true }
        if Int(e.keyCode) == kVK_ANSI_W { onClose?(); return true }
        return false
    }

    override func keyDown(with e: NSEvent) {
        guard let w = window else { return }
        let step: CGFloat = e.modifierFlags.contains(.shift) ? 10 : 1
        var o = w.frame.origin
        switch Int(e.keyCode) {
        case kVK_Escape: onClose?(); return
        case kVK_ANSI_0: minimized = false; zoom = 100; w.alphaValue = 1; resize(); return
        case kVK_LeftArrow: o.x -= step
        case kVK_RightArrow: o.x += step
        case kVK_UpArrow: o.y += step
        case kVK_DownArrow: o.y -= step
        default: return
        }
        w.setFrameOrigin(o)
    }
}

@MainActor
enum Pins {
    private static var panels: [PinPanel] = []

    static func add(_ image: CGImage, frame: CGRect) {
        let panel = PinPanel(contentRect: frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.hasShadow = true
        panel.isReleasedWhenClosed = false
        panel.hidesOnDeactivate = false
        panel.animationBehavior = .none
        let view = PinView(image: image, size: frame.size)
        view.onClose = { [weak panel] in
            guard let panel else { return }
            panel.orderOut(nil)
            panels.removeAll { $0 === panel }
        }
        panel.contentView = view
        panels.append(panel)
        panel.makeKeyAndOrderFront(nil)
        panel.makeFirstResponder(view)
    }

    static func closeAll() {
        panels.forEach { $0.orderOut(nil) }
        panels.removeAll()
    }
}
