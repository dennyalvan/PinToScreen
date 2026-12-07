# PinToScreen

Screenshot, anotasi, pin ke layar, dan OCR untuk Windows dan macOS.

## Unduh

Buka halaman **Releases** repo ini, lalu ambil file terbaru:

| Sistem | File |
| --- | --- |
| Windows 10/11 | `PinToScreen.exe` |
| macOS (Apple Silicon) | `PinToScreen-macOS.zip` |

### Windows
Taruh `PinToScreen.exe` di folder mana saja lalu jalankan (tanpa instalasi).
Kalau SmartScreen muncul: **More info > Run anyway**.

### macOS
1. Ekstrak zip, pindahkan `PinToScreen.app` ke **Applications**.
2. Buka sekali. Karena aplikasi ini tidak ditandatangani dengan akun developer Apple, macOS akan menolaknya.
   Buka **System Settings > Privacy & Security**, lalu klik **Open Anyway**.
3. Izinkan **Screen & System Audio Recording**, lalu buka ulang aplikasinya.
   Setelah memperbarui versi, izin ini mungkin perlu diberikan lagi.

Ikon pin muncul di menu bar.

## Hotkey bawaan

| Fungsi | Windows | macOS |
| --- | --- | --- |
| Capture region + edit (toolbar anotasi, lalu Copy/Save/Pin) | Ctrl+Alt+C | ⌃⌥C |
| Capture & pin langsung | Ctrl+Alt+X | ⌃⌥X |
| OCR area | Ctrl+Alt+Space | ⌃⌥Space |
| Pin dari clipboard | Ctrl+Alt+V | ⌃⌥V |

Semua bisa diganti di **Pengaturan**.

## Fitur
- Panah lurus, panah sketsa melengkung, garis, kotak, kotak blok, pena, marker, teks
- Teks bisa digeser sambil tetap diedit
- Toolbar: seret tombol untuk mengurutkan, seret pegangan titik tiga untuk memindahkan, klik dua kali untuk reset
- Pin: klik kanan menutup, scroll memperbesar, Ctrl+scroll transparansi, klik dua kali mengecilkan
- OCR lokal memakai mesin bawaan sistem

## Build sendiri
- Windows: `powershell -ExecutionPolicy Bypass -File windows\build.ps1`
- macOS: `sh macos/build.sh`
