// Overlay pemilihan area dan editor bergaya Lightshot (satu per layar).
// Gelap, bingkai, dan pegangan seleksi memakai CALayer (digambar GPU) agar pergerakannya halus.
import AppKit
import Carbon.HIToolbox

enum SelectionAction { case cancel, pin, copy, save, ocr }

final class OverlayWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}

final class FlippedView: NSView {
    override var isFlipped: Bool { true }
}

final class CanvasView: NSView {
    private enum Drag { case none, create, move, resize, draw, moveText, moveBar, reorder }

    private static let toolItems: [Glyph] = [.arrow, .sketchArrow, .line, .rect, .fillRect, .pen, .marker, .text, .color, .undo]
    private static let actionItems: [Glyph] = [.pin, .copy, .save, .ocr, .close]
    private static let toolTips = ["Panah (Shift: 45°)", "Panah sketsa (Shift: balik lengkung)", "Garis (Shift: 45°)", "Kotak (Shift: persegi)",
        "Kotak blok", "Pena", "Marker (Shift: lurus)", "Teks (Esc: selesai)", "Warna", "Urungkan (⌘Z)"]
    private static let actionTips = ["Pin ke layar (Enter)", "Salin (⌘C)", "Simpan (⌘S)", "Baca teks / OCR", "Tutup (Esc)"]
    private static let palette: [NSColor] = [
        NSColor(srgbRed: 0.92, green: 0.16, blue: 0.16, alpha: 1), .orange, .yellow, NSColor(srgbRed: 0.16, green: 0.71, blue: 0.27, alpha: 1), .cyan,
        NSColor(srgbRed: 0.1, green: 0.43, blue: 0.9, alpha: 1), .purple, .systemPink, .white, .black]

    // Diingat antar-capture selama aplikasi berjalan.
    private static var color = palette[0]
    private static var level = 3

    private let cell: CGFloat = 28, pad: CGFloat = 3, gap: CGFloat = 6, grip: CGFloat = 12

    private let ocrMode: Bool // mode sederhana: tanpa toolbar, selesai begitu area dipilih (OCR atau instant)
    private let ocrOnly: Bool
    private let instant: SelectionAction?
    private let dimLayer = CAShapeLayer()
    private let borderBase = CAShapeLayer()
    private let borderDash = CAShapeLayer()
    private let handleLayer = CAShapeLayer()

    private(set) var selection = CGRect.zero
    private(set) var shapes: [Shape] = []
    private var undoStack: [[Shape]] = []
    private var redoStack: [[Shape]] = []
    private var original: TextShape?
    private var originalIndex = 0
    private var textAtDragStart = CGPoint.zero
    private var textMoved = false
    private var autoText = false

    private var selAtDragStart = CGRect.zero
    private var mouse = CGPoint(x: -100, y: -100)
    private var anchor = CGPoint.zero
    private var drag = Drag.none
    private(set) var tool = Tool.none
    private var active: Shape?
    private var paletteOpen = false
    private var handle = -1
    private var pressBar = 0       // 0 tidak ada, 1 toolbar alat, 2 toolbar aksi
    private var pressSlot = -1
    private var barOffsetAtStart = CGPoint.zero
    private var swallowUp = false

    private(set) var toolOrder = Prefs.order("tool", count: 10)
    private(set) var actionOrder = Prefs.order("action", count: 5)
    private var toolOffset = Prefs.offset("tool")
    private var actionOffset = Prefs.offset("action")

    private var caretTimer: Timer?

    var onFinish: ((SelectionAction, CanvasView) -> Void)?
    var onBegin: ((CanvasView) -> Void)?

    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    init(frame: CGRect, chrome: NSView, ocrMode: Bool, instant: SelectionAction?) {
        self.ocrMode = ocrMode || instant != nil
        self.ocrOnly = ocrMode
        self.instant = instant
        super.init(frame: frame)
        allowedTouchTypes = [.indirect] // sentuhan trackpad, untuk tahu kapan jari diangkat
        dimLayer.fillRule = .evenOdd
        dimLayer.fillColor = NSColor(white: 0, alpha: 0.47).cgColor
        borderBase.fillColor = nil
        borderBase.strokeColor = NSColor.black.cgColor
        borderBase.lineWidth = 1
        borderDash.fillColor = nil
        borderDash.strokeColor = NSColor.white.cgColor
        borderDash.lineWidth = 1
        borderDash.lineDashPattern = [4, 4]
        handleLayer.fillColor = NSColor.black.cgColor
        handleLayer.strokeColor = NSColor.white.cgColor
        handleLayer.lineWidth = 1
        chrome.wantsLayer = true
        [dimLayer, borderBase, borderDash, handleLayer].forEach { chrome.layer?.addSublayer($0) }
        refresh()
        caretTimer = Timer.scheduledTimer(withTimeInterval: 0.53, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self, let t = self.active as? TextShape else { return }
                t.caretOn.toggle()
                self.needsDisplay = true
            }
        }
    }

    required init?(coder: NSCoder) { fatalError() }

    func shutdown() { caretTimer?.invalidate() }

    func clearSelection() {
        commit()
        selection = .zero
        shapes = []
        undoStack = []
        redoStack = []
        refresh()
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach { removeTrackingArea($0) }
        addTrackingArea(NSTrackingArea(rect: bounds, options: [.activeAlways, .mouseMoved, .mouseEnteredAndExited, .inVisibleRect], owner: self, userInfo: nil))
    }

    // MARK: tata letak

    private var barsVisible: Bool {
        !ocrMode && !selection.isEmpty && [.none, .draw, .moveText, .moveBar, .reorder].contains(drag)
    }

    private func clamp(_ r: CGRect) -> CGRect {
        var q = r
        q.origin.x = max(0, min(q.origin.x, bounds.width - q.width))
        q.origin.y = max(0, min(q.origin.y, bounds.height - q.height))
        return q
    }

    // Satu toolbar tegak di samping area: alat di atas, aksi di bawah, satu panel.
    private func toolHeight() -> CGFloat { cell * 10 + pad * 2 + grip }

    private func autoColumn() -> CGRect {
        let size = CGSize(width: cell + pad * 2, height: toolHeight() + cell * 5 + pad * 2)
        var x = selection.maxX + gap
        if x + size.width > bounds.width { x = selection.minX - gap - size.width }
        if x < 0 { x = max(0, min(selection.maxX, bounds.width - size.width)) }
        let y = max(0, min(selection.maxY - size.height, bounds.height - size.height))
        return CGRect(origin: CGPoint(x: x, y: y), size: size)
    }

    private func autoToolBar() -> CGRect {
        let c = autoColumn()
        return CGRect(x: c.minX, y: c.minY, width: c.width, height: toolHeight())
    }

    private func autoActionBar() -> CGRect {
        let c = autoColumn()
        return CGRect(x: c.minX, y: c.minY + toolHeight(), width: c.width, height: cell * 5 + pad * 2)
    }

    private func shifted(_ r: CGRect, _ o: CGPoint) -> CGRect { o == .zero ? r : clamp(r.offsetBy(dx: o.x, dy: o.y)) }
    func actionBar() -> CGRect { shifted(autoActionBar(), toolOffset) }
    func toolBar() -> CGRect { shifted(autoToolBar(), toolOffset) }

    func toolButton(_ i: Int) -> CGRect {
        let t = toolBar()
        return CGRect(x: t.minX + pad, y: t.minY + pad + grip + CGFloat(i) * cell, width: cell, height: cell)
    }

    func actionButton(_ i: Int) -> CGRect {
        let t = actionBar()
        return CGRect(x: t.minX + pad, y: t.minY + pad + CGFloat(i) * cell, width: cell, height: cell)
    }

    private func paletteBox() -> CGRect {
        let colorButton = toolButton(toolOrder.firstIndex(of: 8) ?? 8)
        let size = CGSize(width: cell * 5 + pad * 2, height: cell * 2 + pad * 2)
        var x = toolBar().minX - size.width - pad
        if x < 0 { x = toolBar().maxX + pad }
        return CGRect(origin: CGPoint(x: x, y: min(colorButton.minY, bounds.height - size.height)), size: size)
    }

    private func swatch(_ i: Int) -> CGRect {
        let p = paletteBox()
        return CGRect(x: p.minX + pad + CGFloat(i % 5) * cell, y: p.minY + pad + CGFloat(i / 5) * cell, width: cell, height: cell)
    }

    private func index(in bar: CGRect, _ p: CGPoint, vertical: Bool, count: Int, lead: CGFloat? = nil) -> Int {
        if !bar.contains(p) { return -1 }
        let along = (vertical ? p.y - bar.minY : p.x - bar.minX) - pad - (lead ?? grip)
        if along < 0 { return -1 }
        let i = Int(along / cell)
        return i < count ? i : -1
    }

    // Toolbar yang pegangannya ada di titik p: 1 alat, 2 aksi, 0 bukan pegangan.
    private func gripAt(_ p: CGPoint) -> Int {
        if !barsVisible || (paletteOpen && paletteBox().contains(p)) { return 0 }
        let t = toolBar()
        return t.contains(p) && p.y < t.minY + pad + grip ? 1 : 0
    }

    private func overBars(_ p: CGPoint) -> Bool {
        barsVisible && (toolBar().contains(p) || actionBar().contains(p) || (paletteOpen && paletteBox().contains(p)))
    }

    private func handlePoints() -> [CGPoint] {
        let l = selection.minX, t = selection.minY, r = selection.maxX, b = selection.maxY, cx = selection.midX, cy = selection.midY
        return [CGPoint(x: l, y: t), CGPoint(x: cx, y: t), CGPoint(x: r, y: t), CGPoint(x: r, y: cy),
                CGPoint(x: r, y: b), CGPoint(x: cx, y: b), CGPoint(x: l, y: b), CGPoint(x: l, y: cy)]
    }

    private func handleAt(_ p: CGPoint) -> Int {
        if selection.isEmpty { return -1 }
        return handlePoints().firstIndex { abs(p.x - $0.x) <= 6 && abs(p.y - $0.y) <= 6 } ?? -1
    }

    // Area pegang kotak teks yang sedang diketik: sedikit lebih luas dari bingkainya.
    private func inGrabArea(_ t: TextShape, _ p: CGPoint) -> Bool { t.bounds.insetBy(dx: -14, dy: -14).contains(p) }

    private func textIndex(at p: CGPoint) -> Int {
        shapes.lastIndex { $0 is TextShape && $0.bounds.contains(p) } ?? -1
    }

    private func overText(_ p: CGPoint) -> Bool {
        if ocrMode || !(tool == .none || tool == .text) { return false }
        if let t = active as? TextShape, inGrabArea(t, p) { return true }
        return selection.contains(p) && textIndex(at: p) >= 0
    }

    // MARK: menggambar

    private func refresh() {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        let dim = CGMutablePath()
        dim.addRect(bounds)
        if !selection.isEmpty { dim.addRect(selection) }
        dimLayer.path = dim
        let border = selection.isEmpty ? nil : CGPath(rect: selection.insetBy(dx: 0.5, dy: 0.5), transform: nil)
        borderBase.path = border
        borderDash.path = border
        let handles = CGMutablePath()
        if !selection.isEmpty { handlePoints().forEach { handles.addRect(CGRect(x: $0.x - 3, y: $0.y - 3, width: 6, height: 6)) } }
        handleLayer.path = handles
        CATransaction.commit()
        needsDisplay = true
    }

    override func draw(_ dirtyRect: NSRect) {
        if !selection.isEmpty {
            NSGraphicsContext.saveGraphicsState()
            NSBezierPath(rect: selection).addClip()
            shapes.forEach { $0.draw() }
            active?.draw()
            NSGraphicsContext.restoreGraphicsState()
            let text = "\(Int(selection.width))x\(Int(selection.height))"
            var y = selection.minY - 24
            if y < 0 { y = selection.minY + 4 }
            label(text, at: CGPoint(x: selection.minX, y: y))
        }
        if barsVisible {
            // Satu panel membungkus alat dan aksi; garis pemisah tipis di antaranya.
            let column = toolBar().union(actionBar())
            panel(column)
            NSColor.gray.setStroke()
            let sep = NSBezierPath()
            sep.move(to: CGPoint(x: column.minX + pad, y: actionBar().minY))
            sep.line(to: CGPoint(x: column.maxX - pad, y: actionBar().minY))
            sep.stroke()
            drawBar(toolBar(), isTools: true)
            drawBar(actionBar(), isTools: false)
            if paletteOpen { drawPalette() }
        }
        if let hint = hintText(), bounds.contains(mouse) {
            label(hint, at: CGPoint(x: mouse.x + 14, y: mouse.y + 20), keepNear: mouse)
        }
    }

    private func label(_ text: String, at p: CGPoint, keepNear: CGPoint? = nil) {
        let attributes: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 12), .foregroundColor: NSColor.white]
        let s = (text as NSString).size(withAttributes: attributes)
        var r = CGRect(x: p.x, y: p.y, width: s.width + 10, height: s.height + 4)
        if let n = keepNear {
            if r.maxX > bounds.width { r.origin.x = n.x - r.width - 6 }
            if r.maxY > bounds.height { r.origin.y = n.y - r.height - 6 }
        }
        NSColor(white: 0, alpha: 0.82).setFill()
        NSBezierPath(roundedRect: r, xRadius: 3, yRadius: 3).fill()
        (text as NSString).draw(at: CGPoint(x: r.minX + 5, y: r.minY + 2), withAttributes: attributes)
    }

    private func hintText() -> String? {
        if selection.isEmpty { return drag == .none ? (ocrOnly ? "Select text area (OCR)" : instant == .pin ? "Select area to pin" : instant == .copy ? "Select area to copy" : "Select area") : nil }
        if drag != .none || !barsVisible { return nil }
        if gripAt(mouse) != 0 { return "Seret untuk pindah (klik 2x: reset)" }
        let t = index(in: toolBar(), mouse, vertical: true, count: 10)
        if t >= 0 { return CanvasView.toolTips[toolOrder[t]] }
        let a = index(in: actionBar(), mouse, vertical: true, count: 5, lead: 0)
        if a >= 0 { return CanvasView.actionTips[actionOrder[a]] }
        return nil
    }

    private func panel(_ r: CGRect) {
        let p = NSBezierPath(roundedRect: r, xRadius: 4, yRadius: 4)
        NSColor(white: 0.93, alpha: 1).setFill()
        p.fill()
        NSColor.gray.setStroke()
        p.stroke()
    }

    private func drawBar(_ bar: CGRect, isTools: Bool) {
        if isTools {
            NSColor.gray.setFill()
            for k in [CGFloat(-1), 0, 1] {
                let c = CGPoint(x: bar.midX, y: bar.minY + pad + grip / 2 + k * 4)
                CGRect(x: c.x - 1, y: c.y - 1, width: 2, height: 2).fill()
            }
        }
        let items = isTools ? CanvasView.toolItems : CanvasView.actionItems
        let order = isTools ? toolOrder : actionOrder
        for i in 0..<items.count {
            let b = isTools ? toolButton(i) : actionButton(i)
            let id = order[i]
            let moving = drag == .reorder && pressBar == (isTools ? 1 : 2) && pressSlot == i
            let hover = moving || (drag == .none && b.contains(mouse))
            let on = isTools && id < 8 && tool.rawValue == id + 1
            if moving { NSColor(srgbRed: 1, green: 0.89, blue: 0.59, alpha: 1).setFill(); b.fill() }
            else if on { NSColor(srgbRed: 0.75, green: 0.84, blue: 0.94, alpha: 1).setFill(); b.fill() }
            else if hover { NSColor.white.setFill(); b.fill() }
            let tint = items[id] == .color ? CanvasView.color
                : (on || hover ? NSColor(srgbRed: 0.07, green: 0.47, blue: 0.78, alpha: 1) : NSColor(white: 0.18, alpha: 1))
            Icons.draw(items[id], in: b.insetBy(dx: 5, dy: 5), color: tint)
        }
    }

    private func drawPalette() {
        panel(paletteBox())
        for (i, c) in CanvasView.palette.enumerated() {
            let r = swatch(i).insetBy(dx: 3, dy: 3)
            c.setFill()
            r.fill()
            (c == CanvasView.color ? NSColor.systemBlue : NSColor.gray).setStroke()
            NSBezierPath(rect: r).stroke()
        }
    }

    // Hasil akhir: area terpilih beserta anotasinya, pada resolusi asli layar.
    func export(_ shot: CGImage, annotations: Bool) -> CGImage? {
        let scale = CGFloat(shot.width) / bounds.width
        let px = CGRect(x: selection.minX * scale, y: selection.minY * scale, width: selection.width * scale, height: selection.height * scale).integral
        guard let crop = shot.cropping(to: px) else { return nil }
        if !annotations { return crop }
        guard let ctx = CGContext(data: nil, width: crop.width, height: crop.height, bitsPerComponent: 8, bytesPerRow: 0,
            space: shot.colorSpace ?? CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return crop }
        ctx.draw(crop, in: CGRect(x: 0, y: 0, width: crop.width, height: crop.height))
        ctx.translateBy(x: 0, y: CGFloat(crop.height))
        ctx.scaleBy(x: scale, y: -scale)
        ctx.translateBy(x: -px.minX / scale, y: -px.minY / scale)
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx, flipped: true)
        shapes.forEach { $0.draw() }
        NSGraphicsContext.restoreGraphicsState()
        return ctx.makeImage()
    }

    // MARK: anotasi

    private func remember() {
        undoStack.append(shapes)
        redoStack.removeAll()
    }

    private func commit() {
        guard let s = active else { return }
        active = nil
        let t = s as? TextShape
        t?.editing = false
        if let before = original, let t {
            // Teks lama dikembalikan ke urutannya; riwayat hanya dicatat kalau ada perubahan.
            original = nil
            shapes.insert(before, at: originalIndex)
            let same = t.isValid && t.origin == before.origin && t.level == before.level && t.color == before.color && t.value == before.value
            if !same {
                remember()
                shapes.remove(at: originalIndex)
                if t.isValid { shapes.insert(t, at: originalIndex) }
            }
            return
        }
        if !s.isValid { return }
        remember()
        shapes.append(s)
    }

    private func pickUpText(_ i: Int) {
        guard let t = shapes[i] as? TextShape else { return }
        originalIndex = i
        original = t
        shapes.remove(at: i)
        let c = t.copy()
        active = c
    }

    private func undo() {
        commit()
        guard let last = undoStack.popLast() else { return }
        redoStack.append(shapes)
        shapes = last
    }

    private func redo() {
        commit()
        guard let next = redoStack.popLast() else { return }
        undoStack.append(shapes)
        shapes = next
    }

    private func setTool(_ t: Tool) {
        commit()
        tool = tool == t ? .none : t
        autoText = false
        paletteOpen = tool != .none // pilih alat sekaligus pilih warna, baru gambar
    }

    private func finish(_ a: SelectionAction) {
        if a != .cancel && selection.isEmpty { return }
        commit()
        onFinish?(a, self)
    }

    // MARK: interaksi

    private func point(_ e: NSEvent) -> CGPoint {
        let p = convert(e.locationInWindow, from: nil)
        return CGPoint(x: p.x.rounded(), y: p.y.rounded())
    }

    private func updateCursor(_ p: CGPoint) {
        if drag == .moveBar || drag == .move || drag == .moveText { NSCursor.closedHand.set(); return }
        if drag == .reorder { NSCursor.pointingHand.set(); return }
        if drag == .create || drag == .draw { NSCursor.arrow.set(); return }
        if overBars(p) { (gripAt(p) != 0 ? NSCursor.openHand : NSCursor.arrow).set(); return }
        if overText(p) { NSCursor.openHand.set(); return }
        let h = handleAt(p)
        if h == 1 || h == 5 { NSCursor.resizeUpDown.set() }
        else if h == 3 || h == 7 { NSCursor.resizeLeftRight.set() }
        else if h >= 0 { NSCursor.crosshair.set() }
        else if selection.contains(p) && tool == .text { NSCursor.iBeam.set() }
        else if selection.contains(p) && tool == .none { NSCursor.openHand.set() }
        else { NSCursor.arrow.set() }
    }

    override func mouseEntered(with e: NSEvent) {
        window?.makeKey()
        window?.makeFirstResponder(self)
    }

    override func mouseExited(with e: NSEvent) {
        mouse = CGPoint(x: -100, y: -100)
        needsDisplay = true
    }

    override func mouseMoved(with e: NSEvent) { pointerMove(point(e), shift: e.modifierFlags.contains(.shift)) }
    override func mouseDragged(with e: NSEvent) { pointerMove(point(e), shift: e.modifierFlags.contains(.shift)) }

    override func mouseDown(with e: NSEvent) {
        swallowUp = false
        let p = point(e)
        if e.clickCount == 2 {
            let g = gripAt(p)
            if g != 0 { resetBar(g); swallowUp = true; return }
            if tool == .none && !ocrMode && selection.contains(p) && !overBars(p) { swallowUp = true; finish(.pin); return }
        }
        pointerDown(p)
    }

    override func mouseUp(with e: NSEvent) { pointerUp(point(e), shift: e.modifierFlags.contains(.shift)) }

    override func touchesEnded(with e: NSEvent) {
        if e.touches(matching: .touching, in: nil).isEmpty { fingersLifted(shift: e.modifierFlags.contains(.shift)) }
    }

    // Dengan "ketuk dua kali lalu seret", macOS menahan mouseUp setelah jari diangkat.
    // Seretan diselesaikan saat itu juga, lalu mouseUp yang datang belakangan diabaikan.
    func fingersLifted(shift: Bool) {
        // Ketukan tanpa geser dibiarkan, supaya ketukan pertama dari ketuk-dua-kali tidak mengakhiri seretan.
        if drag == .none || swallowUp || max(abs(mouse.x - anchor.x), abs(mouse.y - anchor.y)) <= 5 { return }
        pointerUp(mouse, shift: shift)
        swallowUp = true
    }

    override func rightMouseUp(with e: NSEvent) {
        // Klik kanan: lepas alat dulu, baru menutup, agar coretan tidak hilang tak sengaja.
        if tool != .none || paletteOpen { commit(); tool = .none; autoText = false; paletteOpen = false; refresh() }
        else { finish(.cancel) }
    }

    private func resetBar(_ g: Int) {
        if g == 1 { toolOrder = Array(0..<10); toolOffset = .zero }
        else { actionOrder = Array(0..<5); actionOffset = .zero }
        drag = .none
        pressBar = 0
        saveLayout()
        refresh()
    }

    private func saveLayout() {
        Prefs.setOrder("tool", toolOrder)
        Prefs.setOrder("action", actionOrder)
        Prefs.setOffset("tool", toolOffset)
        Prefs.setOffset("action", actionOffset)
    }

    // Tekan di toolbar: pegangan menggeser seluruh toolbar, tombol bisa diklik atau diseret.
    private func pressOnBar(_ p: CGPoint) {
        anchor = p
        pressBar = 0
        pressSlot = -1
        let g = gripAt(p)
        if g != 0 {
            pressBar = g
            let now = g == 1 ? toolBar() : actionBar()
            let auto = g == 1 ? autoToolBar() : autoActionBar()
            barOffsetAtStart = CGPoint(x: now.minX - auto.minX, y: now.minY - auto.minY)
            drag = .moveBar
        } else if !(paletteOpen && paletteBox().contains(p)) {
            let t = index(in: toolBar(), p, vertical: true, count: 10)
            let a = index(in: actionBar(), p, vertical: true, count: 5, lead: 0)
            if t >= 0 { pressBar = 1; pressSlot = t }
            else if a >= 0 { pressBar = 2; pressSlot = a }
        }
        refresh()
    }

    // Tombol yang diseret langsung pindah ke posisi di bawah kursor.
    private func reorder(to p: CGPoint) {
        let vertical = pressBar == 1
        var order = vertical ? toolOrder : actionOrder
        let slot = index(in: vertical ? toolBar() : actionBar(), p, vertical: true, count: order.count, lead: vertical ? grip : 0)
        if slot < 0 || slot == pressSlot { return }
        let id = order.remove(at: pressSlot)
        order.insert(id, at: slot)
        if vertical { toolOrder = order } else { actionOrder = order }
        pressSlot = slot
    }

    func pointerDown(_ p: CGPoint) {
        mouse = p
        if overBars(p) { pressOnBar(p); return }
        pressBar = 0
        paletteOpen = false
        anchor = p
        selAtDragStart = selection
        handle = handleAt(p)
        if handle < 0 && overText(p) {
            if !((active as? TextShape).map { inGrabArea($0, p) } ?? false) {
                commit()
                let i = textIndex(at: p)
                if i >= 0 { pickUpText(i) }
            }
            if let t = active as? TextShape {
                textAtDragStart = t.origin
                textMoved = false
                drag = .moveText
                refresh()
                return
            }
        }
        commit()
        if autoText { tool = .none; autoText = false }
        if handle >= 0 { drag = .resize }
        else if tool != .none {
            if selection.contains(p) {
                active = Shape.create(tool, at: p, color: CanvasView.color, level: CanvasView.level)
                drag = .draw
            }
        } else if selection.contains(p) { drag = .move }
        else {
            drag = .create
            selection = .zero
            shapes = []
            undoStack = []
            redoStack = []
            onBegin?(self)
        }
        refresh()
    }

    private func span(_ l: CGFloat, _ t: CGFloat, _ r: CGFloat, _ b: CGFloat) -> CGRect {
        CGRect(x: min(l, r), y: min(t, b), width: abs(r - l), height: abs(b - t)).intersection(bounds)
    }

    // Teks dijaga tetap di dalam area terpilih agar tidak terpotong habis.
    private func moveText(to p: CGPoint) {
        guard let t = active as? TextShape else { return }
        t.origin = CGPoint(x: max(selection.minX, min(selection.maxX - 10, p.x)), y: max(selection.minY, min(selection.maxY - 10, p.y)))
    }

    func pointerMove(_ p: CGPoint, shift: Bool) {
        mouse = p
        if drag == .none && pressBar != 0 && pressSlot >= 0 && max(abs(p.x - anchor.x), abs(p.y - anchor.y)) > 5 {
            drag = .reorder
            paletteOpen = false
        }
        switch drag {
        case .reorder:
            reorder(to: p)
        case .moveBar:
            if p != anchor {
                let o = CGPoint(x: barOffsetAtStart.x + p.x - anchor.x, y: barOffsetAtStart.y + p.y - anchor.y)
                if pressBar == 1 { toolOffset = o } else { actionOffset = o }
            }
        case .create:
            selection = span(anchor.x, anchor.y, p.x, p.y)
        case .move:
            selection = clamp(selAtDragStart.offsetBy(dx: p.x - anchor.x, dy: p.y - anchor.y))
        case .resize:
            var l = selAtDragStart.minX, t = selAtDragStart.minY, r = selAtDragStart.maxX, b = selAtDragStart.maxY
            if [0, 6, 7].contains(handle) { l = p.x }
            if [2, 3, 4].contains(handle) { r = p.x }
            if [0, 1, 2].contains(handle) { t = p.y }
            if [4, 5, 6].contains(handle) { b = p.y }
            selection = span(l, t, r, b)
        case .draw:
            active?.drag(p, shift: shift)
        case .moveText:
            if abs(p.x - anchor.x) > 2 || abs(p.y - anchor.y) > 2 { textMoved = true }
            if textMoved { moveText(to: CGPoint(x: textAtDragStart.x + p.x - anchor.x, y: textAtDragStart.y + p.y - anchor.y)) }
        case .none:
            break
        }
        updateCursor(p)
        refresh()
    }

    func pointerUp(_ p: CGPoint, shift: Bool) {
        if swallowUp { swallowUp = false; return }
        if drag == .moveBar || drag == .reorder {
            pointerMove(p, shift: shift)
            drag = .none
            pressBar = 0
            saveLayout()
            refresh()
            return
        }
        pressBar = 0
        if drag == .none {
            if paletteOpen && paletteBox().contains(p) {
                for i in 0..<CanvasView.palette.count where swatch(i).contains(p) {
                    CanvasView.color = CanvasView.palette[i]
                    paletteOpen = false
                    active?.color = CanvasView.color
                }
            } else if barsVisible {
                let t = index(in: toolBar(), p, vertical: true, count: 10)
                let a = index(in: actionBar(), p, vertical: true, count: 5, lead: 0)
                if t >= 0 {
                    let id = toolOrder[t]
                    if id < 8 { setTool(Tool(rawValue: id + 1)!) }
                    else if id == 8 { paletteOpen.toggle() }
                    else { undo() }
                } else if a >= 0 {
                    finish([SelectionAction.pin, .copy, .save, .ocr, .cancel][actionOrder[a]])
                    return
                }
            }
            refresh()
            return
        }
        pointerMove(p, shift: shift)
        let was = drag
        drag = .none
        if was == .draw {
            if !(active is TextShape) { commit() } // teks tetap diedit sampai Esc / klik lain
        } else if was == .moveText {
            // Setelah digeser tetap dalam mode ketik.
            if tool == .none { tool = .text; autoText = true }
            (active as? TextShape)?.caretOn = true
        } else if selection.width < 3 || selection.height < 3 {
            selection = .zero
        } else if ocrMode && was == .create {
            finish(ocrOnly ? .ocr : instant ?? .cancel)
            return
        }
        updateCursor(p)
        refresh()
    }

    // Scroll mengatur ketebalan garis / ukuran teks.
    override func scrollWheel(with e: NSEvent) {
        if ocrMode || e.scrollingDeltaY == 0 { return }
        CanvasView.level = max(1, min(12, CanvasView.level + (e.scrollingDeltaY > 0 ? 1 : -1)))
        active?.level = CanvasView.level
        refresh()
    }

    override func performKeyEquivalent(with e: NSEvent) -> Bool {
        if !e.modifierFlags.contains(.command) { return false }
        keyDown(with: e)
        return true
    }

    override func keyDown(with e: NSEvent) {
        let code = Int(e.keyCode)
        let command = e.modifierFlags.contains(.command) || e.modifierFlags.contains(.control)
        let shift = e.modifierFlags.contains(.shift)
        let arrows: [Int: CGPoint] = [kVK_LeftArrow: CGPoint(x: -1, y: 0), kVK_RightArrow: CGPoint(x: 1, y: 0),
                                      kVK_UpArrow: CGPoint(x: 0, y: -1), kVK_DownArrow: CGPoint(x: 0, y: 1)]
        let isReturn = code == kVK_Return || code == kVK_ANSI_KeypadEnter

        if let t = active as? TextShape {
            if code == kVK_Escape || (command && isReturn) { commit() }
            else if let d = arrows[code] {
                let step: CGFloat = shift ? 10 : 1
                moveText(to: CGPoint(x: t.origin.x + d.x * step, y: t.origin.y + d.y * step))
            } else if command {
                if code == kVK_ANSI_V, let s = NSPasteboard.general.string(forType: .string) { t.value += s.replacingOccurrences(of: "\r", with: "") }
            } else if code == kVK_Delete { if !t.value.isEmpty { t.value.removeLast() } }
            else if isReturn { t.value += "\n" }
            else if let c = e.characters, !c.isEmpty,
                    c.unicodeScalars.allSatisfy({ $0.value >= 32 && !(0xF700...0xF8FF).contains($0.value) }) { t.value += c }
            t.caretOn = true
            refresh()
            return
        }

        if code == kVK_Escape { finish(.cancel); return }
        if ocrMode { return }
        if isReturn { finish(.pin) }
        else if command && code == kVK_ANSI_C { finish(.copy) }
        else if command && code == kVK_ANSI_S { finish(.save) }
        else if command && code == kVK_ANSI_Z { if shift { redo() } else { undo() }; refresh() }
        else if command && code == kVK_ANSI_Y { redo(); refresh() }
        else if command && code == kVK_ANSI_A { selection = bounds; drag = .none; onBegin?(self); refresh() }
        else if let d = arrows[code], !selection.isEmpty {
            var s = selection
            if shift { s.size.width = max(3, s.width + d.x); s.size.height = max(3, s.height + d.y) }
            else { s = s.offsetBy(dx: d.x, dy: d.y) }
            s = s.intersection(bounds)
            if !s.isEmpty { selection = s }
            refresh()
        }
    }
}

// Satu sesi capture: overlay di semua layar.
@MainActor
final class CaptureSession {
    private var windows: [OverlayWindow] = []
    private var views: [CanvasView] = []
    private var shots: [ObjectIdentifier: CGImage] = [:]
    var onDone: ((SelectionAction, CGImage?, CGRect) -> Void)?

    init(captures: [(NSScreen, CGImage)], ocrMode: Bool, instant: SelectionAction?) {
        for (screen, shot) in captures {
            let window = OverlayWindow(contentRect: screen.frame, styleMask: .borderless, backing: .buffered, defer: false)
            window.level = .screenSaver
            window.isReleasedWhenClosed = false
            window.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
            window.acceptsMouseMovedEvents = true
            window.hasShadow = false
            window.animationBehavior = .none
            let frame = CGRect(origin: .zero, size: screen.frame.size)
            let root = FlippedView(frame: frame)
            root.wantsLayer = true
            let background = NSImageView(frame: frame)
            background.image = NSImage(cgImage: shot, size: screen.frame.size)
            background.imageScaling = .scaleAxesIndependently
            let chrome = FlippedView(frame: frame)
            let canvas = CanvasView(frame: frame, chrome: chrome, ocrMode: ocrMode, instant: instant)
            root.addSubview(background)
            root.addSubview(chrome)
            root.addSubview(canvas)
            window.contentView = root
            shots[ObjectIdentifier(canvas)] = shot
            canvas.onBegin = { [weak self] from in self?.views.filter { $0 !== from }.forEach { $0.clearSelection() } }
            canvas.onFinish = { [weak self] action, view in self?.finish(action, view) }
            windows.append(window)
            views.append(canvas)
        }
    }

    func show() {
        NSApp.activate(ignoringOtherApps: true)
        for (w, v) in zip(windows, views) {
            w.orderFrontRegardless()
            if w.frame.contains(NSEvent.mouseLocation) { w.makeKeyAndOrderFront(nil); w.makeFirstResponder(v) }
        }
    }

    private func finish(_ action: SelectionAction, _ view: CanvasView) {
        var image: CGImage?
        var screenRect = CGRect.zero
        if action != .cancel, let shot = shots[ObjectIdentifier(view)], let window = view.window {
            // OCR membaca gambar asli, tanpa coretan.
            image = view.export(shot, annotations: action != .ocr)
            let s = view.selection
            screenRect = CGRect(x: window.frame.minX + s.minX, y: window.frame.maxY - s.maxY, width: s.width, height: s.height)
        }
        views.forEach { $0.shutdown() }
        windows.forEach { $0.orderOut(nil) }
        NSCursor.arrow.set()
        onDone?(action, image, screenRect)
    }
}
