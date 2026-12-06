// Uji cepat tanpa izin layar: menjalankan interaksi editor pada gambar buatan.
import AppKit

@MainActor
enum SelfTest {
    static func run() -> Int32 {
        // Pengaturan asli tidak disentuh: nilai lama dikembalikan di akhir.
        let keys = ["order.tool", "order.action", "offset.tool.x", "offset.tool.y", "offset.action.x", "offset.action.y"]
        let saved = keys.map { Prefs.store.object(forKey: $0) }
        keys.forEach { Prefs.store.removeObject(forKey: $0) }
        defer { for (k, v) in zip(keys, saved) { Prefs.store.set(v, forKey: k) } }

        var failures: Int32 = 0
        func check(_ name: String, _ ok: Bool) {
            print((ok ? "OK    " : "GAGAL ") + name)
            if !ok { failures += 1 }
        }
        let size = CGSize(width: 1200, height: 800)
        let ctx = CGContext(data: nil, width: 2400, height: 1600, bitsPerComponent: 8, bytesPerRow: 0,
                            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        ctx.setFillColor(CGColor(red: 1, green: 1, blue: 1, alpha: 1))
        ctx.fill(CGRect(x: 0, y: 0, width: 2400, height: 1600))
        let shot = ctx.makeImage()!
        let view = CanvasView(frame: CGRect(origin: .zero, size: size), chrome: FlippedView(frame: CGRect(origin: .zero, size: size)), ocrMode: false, instant: nil)

        func drag(_ a: CGPoint, _ b: CGPoint) {
            view.pointerDown(a)
            for i in 1...10 {
                let t = CGFloat(i) / 10
                view.pointerMove(CGPoint(x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t), shift: false)
            }
            view.pointerUp(b, shift: false)
        }
        func middle(_ r: CGRect) -> CGPoint { CGPoint(x: r.midX, y: r.midY) }

        drag(CGPoint(x: 100, y: 100), CGPoint(x: 800, y: 600))
        check("seleksi area", view.selection == CGRect(x: 100, y: 100, width: 700, height: 500))
        drag(middle(view.toolButton(0)), middle(view.toolButton(3)))
        check("urutan tombol bisa diseret", view.toolOrder == [1, 2, 3, 0, 4, 5, 6, 7, 8, 9])
        let p = middle(view.toolButton(0))
        view.pointerDown(p)
        view.pointerUp(p, shift: false)
        check("klik tombol sesudah diurutkan", view.tool == .sketchArrow)
        drag(CGPoint(x: 200, y: 200), CGPoint(x: 400, y: 450))
        check("panah sketsa tertempel", view.shapes.count == 1)
        let bar = view.toolBar()
        drag(CGPoint(x: bar.midX, y: bar.minY + 8), CGPoint(x: bar.midX + 120, y: bar.minY - 40))
        check("toolbar bisa dipindah", view.toolBar().origin != bar.origin)
        let image = view.export(shot, annotations: true)
        check("ekspor pada resolusi asli", image?.width == 1400 && image?.height == 1000)
        if let image { check("ekspor PNG", Images.png(image) != nil) }
        let tap = CanvasView(frame: CGRect(origin: .zero, size: size), chrome: FlippedView(frame: CGRect(origin: .zero, size: size)), ocrMode: false, instant: nil)
        tap.pointerDown(CGPoint(x: 100, y: 100))
        tap.fingersLifted(shift: false) // ketukan pertama, belum digeser
        tap.pointerMove(CGPoint(x: 500, y: 400), shift: false)
        tap.fingersLifted(shift: false) // jari diangkat, mouseUp belum datang
        let lifted = tap.selection
        tap.pointerUp(CGPoint(x: 900, y: 700), shift: false) // mouseUp yang terlambat
        tap.pointerMove(CGPoint(x: 950, y: 750), shift: false)
        check("seleksi selesai saat jari diangkat", lifted == CGRect(x: 100, y: 100, width: 400, height: 300) && tap.selection == lifted)
        tap.shutdown()
        view.shutdown()
        return failures == 0 ? 0 : 1
    }
}
