// Bentuk anotasi dan ikon toolbar. Semua koordinat dalam titik, sumbu y ke bawah.
import AppKit

enum Tool: Int { case none, arrow, sketchArrow, line, rect, fillRect, pen, marker, text }

func roundStroke(_ path: NSBezierPath, _ color: NSColor, _ width: CGFloat) {
    path.lineWidth = width
    path.lineCapStyle = .round
    path.lineJoinStyle = .round
    color.setStroke()
    path.stroke()
}

func polygon(_ points: [CGPoint]) -> NSBezierPath {
    let p = NSBezierPath()
    p.move(to: points[0])
    points.dropFirst().forEach { p.line(to: $0) }
    p.close()
    return p
}

func polyline(_ points: [CGPoint]) -> NSBezierPath {
    let p = NSBezierPath()
    p.move(to: points[0])
    points.dropFirst().forEach { p.line(to: $0) }
    return p
}

func around(_ a: CGPoint, _ b: CGPoint, _ pad: CGFloat) -> CGRect {
    CGRect(x: min(a.x, b.x), y: min(a.y, b.y), width: abs(a.x - b.x), height: abs(a.y - b.y)).insetBy(dx: -pad - 2, dy: -pad - 2)
}

class Shape {
    var color: NSColor = .red
    var level = 3 // ketebalan 1..12
    var stroke: CGFloat { max(1, CGFloat(level)) }

    func drag(_ p: CGPoint, shift: Bool) {}
    func draw() {}
    var bounds: CGRect { .zero }
    var isValid: Bool { true }

    static func create(_ tool: Tool, at start: CGPoint, color: NSColor, level: Int) -> Shape {
        let s: Shape
        switch tool {
        case .arrow: s = LineShape(start, arrow: true)
        case .sketchArrow: s = SketchArrow(start)
        case .line: s = LineShape(start, arrow: false)
        case .rect: s = RectShape(start, filled: false)
        case .fillRect: s = RectShape(start, filled: true)
        case .pen: s = Freehand(start, marker: false)
        case .marker: s = Freehand(start, marker: true)
        default: s = TextShape(start)
        }
        s.color = color
        s.level = level
        return s
    }
}

// Garis lurus dan panah lurus. Shift = kunci sudut 45 derajat.
final class LineShape: Shape {
    let a: CGPoint
    var b: CGPoint
    let arrow: Bool

    init(_ start: CGPoint, arrow: Bool) { a = start; b = start; self.arrow = arrow }

    override func drag(_ p: CGPoint, shift: Bool) {
        var q = p
        if shift {
            let len = hypot(p.x - a.x, p.y - a.y)
            let ang = (atan2(p.y - a.y, p.x - a.x) / (.pi / 4)).rounded() * (.pi / 4)
            q = CGPoint(x: a.x + len * cos(ang), y: a.y + len * sin(ang))
        }
        b = q
    }

    private var head: CGFloat { stroke * 2.8 + 6 }
    override var isValid: Bool { abs(a.x - b.x) + abs(a.y - b.y) > 3 }
    override var bounds: CGRect { around(a, b, arrow ? head : stroke) }

    override func draw() {
        let len = hypot(b.x - a.x, b.y - a.y)
        if !arrow || len < 1 { roundStroke(polyline([a, b]), color, stroke); return }
        let ux = (b.x - a.x) / len, uy = (b.y - a.y) / len
        let h = min(head, len)
        let back = CGPoint(x: b.x - ux * h, y: b.y - uy * h)
        roundStroke(polyline([a, CGPoint(x: b.x - ux * h * 0.7, y: b.y - uy * h * 0.7)]), color, stroke)
        color.setFill()
        polygon([b, CGPoint(x: back.x - uy * h * 0.45, y: back.y + ux * h * 0.45),
                 CGPoint(x: back.x + uy * h * 0.45, y: back.y - ux * h * 0.45)]).fill()
    }
}

// Panah melengkung gaya gambar tangan: satu garis yang menebal dari ekor ke kepala,
// kepalanya mengikuti arah tarikan. Shift = balik sisi lengkungan.
final class SketchArrow: Shape {
    let a: CGPoint
    var b: CGPoint
    var flip = false

    init(_ start: CGPoint) { a = start; b = start }

    override func drag(_ p: CGPoint, shift: Bool) { b = p; flip = shift }

    private var length: CGFloat { hypot(b.x - a.x, b.y - a.y) }
    private var head: CGFloat { min(stroke * 3 + 8, length * 0.35) }
    override var isValid: Bool { length > 6 }
    override var bounds: CGRect { around(a, b, length * 0.24 + stroke + head + 4) }

    override func draw() {
        let len = length
        if len < 2 { return }
        let ax = (b.x - a.x) / len, ay = (b.y - a.y) / len
        let side0: CGFloat = flip ? 1 : -1
        let nx = -ay * side0, ny = ax * side0
        let c1 = CGPoint(x: a.x + (ax * 0.18 + nx * 0.27) * len, y: a.y + (ay * 0.18 + ny * 0.27) * len)
        let c2 = CGPoint(x: b.x + (-ax * 0.34 + nx * 0.11) * len, y: b.y + (-ay * 0.34 + ny * 0.11) * len)
        let width = stroke * 1.15
        let steps = 48
        var left: [CGPoint] = []
        var right: [CGPoint] = []
        for i in 0...steps {
            let t = CGFloat(i) / CGFloat(steps), s = 1 - t
            let k0 = s * s * s, k1 = 3 * s * s * t, k2 = 3 * s * t * t, k3 = t * t * t
            let x = k0 * a.x + k1 * c1.x + k2 * c2.x + k3 * b.x
            let y = k0 * a.y + k1 * c1.y + k2 * c2.y + k3 * b.y
            let dx = s * s * (c1.x - a.x) + 2 * s * t * (c2.x - c1.x) + t * t * (b.x - c2.x)
            let dy = s * s * (c1.y - a.y) + 2 * s * t * (c2.y - c1.y) + t * t * (b.y - c2.y)
            let d = max(0.001, hypot(dx, dy))
            let half = width * (0.30 + 0.20 * min(1, t * 1.6)) // ekor lebih tipis
            left.append(CGPoint(x: x - dy / d * half, y: y + dx / d * half))
            right.append(CGPoint(x: x + dy / d * half, y: y - dx / d * half))
        }
        color.setFill()
        let outline = polygon(left + right.reversed())
        outline.windingRule = .nonZero
        outline.fill()
        let tail = width * 0.60
        NSBezierPath(ovalIn: CGRect(x: a.x - tail / 2, y: a.y - tail / 2, width: tail, height: tail)).fill()

        // Kepala: dua goresan berujung bulat, sedikit melengkung.
        let tl = max(0.001, hypot(b.x - c2.x, b.y - c2.y))
        let tx = (b.x - c2.x) / tl, ty = (b.y - c2.y) / tl
        for side in [CGFloat(-1), CGFloat(1)] {
            let angle = .pi + side * 42 * .pi / 180
            let ux = tx * cos(angle) - ty * sin(angle)
            let uy = tx * sin(angle) + ty * cos(angle)
            let arm = head * (side < 0 ? 1.08 : 0.95)
            let end = CGPoint(x: b.x + ux * arm, y: b.y + uy * arm)
            let mid = CGPoint(x: b.x + ux * arm * 0.5 - uy * side * arm * 0.07, y: b.y + uy * arm * 0.5 + ux * side * arm * 0.07)
            let p = NSBezierPath()
            p.move(to: b)
            p.curve(to: end, controlPoint1: mid, controlPoint2: mid)
            roundStroke(p, color, width)
        }
    }
}

// Kotak garis tepi atau kotak blok penuh. Shift = persegi.
final class RectShape: Shape {
    let a: CGPoint
    var b: CGPoint
    let filled: Bool

    init(_ start: CGPoint, filled: Bool) { a = start; b = start; self.filled = filled }

    override func drag(_ p: CGPoint, shift: Bool) {
        var q = p
        if shift {
            let side = max(abs(p.x - a.x), abs(p.y - a.y))
            q = CGPoint(x: a.x + side * (p.x < a.x ? -1 : 1), y: a.y + side * (p.y < a.y ? -1 : 1))
        }
        b = q
    }

    private var box: CGRect { CGRect(x: min(a.x, b.x), y: min(a.y, b.y), width: abs(a.x - b.x), height: abs(a.y - b.y)) }
    override var isValid: Bool { box.width > 2 && box.height > 2 }
    override var bounds: CGRect { around(a, b, stroke) }

    override func draw() {
        if filled {
            color.setFill()
            box.fill()
        } else {
            color.setStroke()
            let p = NSBezierPath(rect: box)
            p.lineWidth = stroke
            p.stroke()
        }
    }
}

// Pena bebas dan marker (stabilo tembus pandang).
final class Freehand: Shape {
    var points: [CGPoint]
    let marker: Bool

    init(_ start: CGPoint, marker: Bool) { points = [start]; self.marker = marker }

    override func drag(_ p: CGPoint, shift: Bool) {
        var q = p
        if shift { points = [points[0]]; q.y = points[0].y }
        if points[points.count - 1] != q { points.append(q) }
    }

    private var thickness: CGFloat { marker ? max(8, CGFloat(level) * 5) : stroke }

    override var bounds: CGRect {
        let xs = points.map { $0.x }, ys = points.map { $0.y }
        return around(CGPoint(x: xs.min()!, y: ys.min()!), CGPoint(x: xs.max()!, y: ys.max()!), thickness)
    }

    override func draw() {
        let c = marker ? color.withAlphaComponent(0.4) : color
        if points.count == 1 {
            let d = thickness
            c.setFill()
            NSBezierPath(ovalIn: CGRect(x: points[0].x - d / 2, y: points[0].y - d / 2, width: d, height: d)).fill()
            return
        }
        roundStroke(polyline(points), c, thickness)
    }
}

final class TextShape: Shape {
    var origin: CGPoint
    var value = ""
    var editing = true
    var caretOn = true

    init(_ start: CGPoint) { origin = start }

    func copy() -> TextShape {
        let t = TextShape(origin)
        t.color = color
        t.level = level
        t.value = value
        return t
    }

    override var isValid: Bool { !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }

    private var font: NSFont { NSFont.boldSystemFont(ofSize: CGFloat(12 + level * 3)) }
    private var attributes: [NSAttributedString.Key: Any] { [.font: font, .foregroundColor: color] }
    private var lines: [String] { value.components(separatedBy: "\n") }
    private var lineHeight: CGFloat { ceil(font.ascender - font.descender + font.leading) }

    override var bounds: CGRect {
        let widest = lines.map { (($0 + "W") as NSString).size(withAttributes: attributes).width }.max() ?? 0
        return CGRect(x: origin.x - 4, y: origin.y - 4, width: ceil(widest) + 12, height: CGFloat(lines.count) * lineHeight + 8)
    }

    override func draw() {
        let all = lines
        for (i, line) in all.enumerated() {
            (line as NSString).draw(at: CGPoint(x: origin.x, y: origin.y + CGFloat(i) * lineHeight), withAttributes: attributes)
        }
        if !editing { return }
        let w = (all[all.count - 1] as NSString).size(withAttributes: attributes).width
        let x = origin.x + w + 1, y = origin.y + CGFloat(all.count - 1) * lineHeight
        if caretOn { roundStroke(polyline([CGPoint(x: x, y: y), CGPoint(x: x, y: y + lineHeight)]), color, 2) }
        // Bingkai putus-putus: tanda teks bisa digeser.
        let frame = NSBezierPath(rect: bounds.insetBy(dx: 0.5, dy: 0.5))
        frame.lineWidth = 1
        frame.setLineDash([4, 3], count: 2, phase: 0)
        NSColor(white: 0.35, alpha: 0.7).setStroke()
        frame.stroke()
    }
}

enum Glyph { case arrow, sketchArrow, line, rect, fillRect, pen, marker, text, color, undo, pin, copy, save, ocr, close }

// Ikon vektor pada kisi 20x20.
enum Icons {
    static func draw(_ glyph: Glyph, in r: CGRect, color c: NSColor) {
        NSGraphicsContext.saveGraphicsState()
        defer { NSGraphicsContext.restoreGraphicsState() }
        let u = min(r.width, r.height) / 20
        let t = NSAffineTransform()
        t.translateX(by: r.midX - 10 * u, yBy: r.midY - 10 * u)
        t.scale(by: u)
        t.concat()
        c.setFill()
        func P(_ x: CGFloat, _ y: CGFloat) -> CGPoint { CGPoint(x: x, y: y) }
        func line(_ pts: [CGPoint], _ w: CGFloat = 1.8) { roundStroke(polyline(pts), c, w) }
        func shape(_ pts: [CGPoint]) { roundStroke(polygon(pts), c, 1.8) }
        func fill(_ x: CGFloat, _ y: CGFloat, _ w: CGFloat, _ h: CGFloat) { CGRect(x: x, y: y, width: w, height: h).fill() }
        func curve(_ a: CGPoint, _ c1: CGPoint, _ c2: CGPoint, _ b: CGPoint) {
            let p = NSBezierPath()
            p.move(to: a)
            p.curve(to: b, controlPoint1: c1, controlPoint2: c2)
            roundStroke(p, c, 1.8)
        }
        switch glyph {
        case .arrow:
            line([P(3, 17), P(13, 7)])
            polygon([P(18, 2), P(15.5, 11), P(9, 4.5)]).fill()
        case .sketchArrow:
            curve(P(3, 18), P(3, 9), P(8, 5), P(17, 5))
            line([P(13, 1.5), P(17.5, 5), P(13.5, 9.5)])
        case .line: line([P(3, 17), P(17, 3)])
        case .rect: shape([P(2.5, 4.5), P(17.5, 4.5), P(17.5, 15.5), P(2.5, 15.5)])
        case .fillRect: fill(2, 4, 16, 12)
        case .pen:
            shape([P(13, 2), P(18, 7), P(8, 17), P(2, 18), P(3, 12)])
            line([P(11, 4), P(16, 9)])
        case .marker:
            polygon([P(12, 1), P(19, 8), P(11, 14), P(6, 9)]).fill()
            polygon([P(5.5, 10.5), P(9.5, 14.5), P(3, 15)]).fill()
            c.withAlphaComponent(0.5).setFill()
            fill(2, 17, 16, 3)
        case .text:
            fill(3, 3, 14, 2.6)
            fill(8.7, 3, 2.6, 14)
        case .color:
            fill(3, 3, 14, 14)
            NSColor.gray.setStroke()
            NSBezierPath(rect: CGRect(x: 3, y: 3, width: 14, height: 14)).stroke()
        case .undo:
            curve(P(5, 7), P(12, 3), P(19, 8), P(14, 16))
            line([P(5.5, 2.5), P(4, 7.5), P(9.5, 9)])
        case .pin:
            let rot = NSAffineTransform()
            rot.translateX(by: 10, yBy: 10)
            rot.rotate(byDegrees: 45)
            rot.concat()
            fill(-4, -10, 8, 2.5)
            fill(-2.5, -8, 5, 7)
            fill(-5.5, -1.5, 11, 2.5)
            line([P(0, 1), P(0, 10)])
        case .copy:
            shape([P(3, 6), P(13, 6), P(13, 18), P(3, 18)])
            line([P(7, 3), P(17, 3), P(17, 14)])
        case .save:
            shape([P(3, 3), P(14, 3), P(17, 6), P(17, 17), P(3, 17)])
            fill(6, 3, 7, 5)
            fill(6, 11, 8, 6)
        case .ocr:
            line([P(2, 6), P(2, 2), P(6, 2)])
            line([P(14, 2), P(18, 2), P(18, 6)])
            line([P(18, 14), P(18, 18), P(14, 18)])
            line([P(6, 18), P(2, 18), P(2, 14)])
            line([P(6, 7), P(14, 7)])
            line([P(10, 7), P(10, 14)])
        case .close:
            line([P(4, 4), P(16, 16)], 3)
            line([P(16, 4), P(4, 16)], 3)
        }
    }
}
