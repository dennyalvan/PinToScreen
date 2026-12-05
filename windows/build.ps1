# Compile PinToScreen.exe dengan compiler bawaan Windows (tidak perlu install apa pun).
$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$md = "$env:WINDIR\System32\WinMetadata"
$refs = @(
    'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll',
    "$fw\System.Runtime.dll", "$fw\System.Runtime.WindowsRuntime.dll", "$fw\System.Runtime.InteropServices.WindowsRuntime.dll",
    "$md\Windows.Foundation.winmd", "$md\Windows.Media.winmd", "$md\Windows.Graphics.winmd", "$md\Windows.Storage.winmd", "$md\Windows.Globalization.winmd"
) | ForEach-Object { "/r:$_" }
$sources = Get-ChildItem $PSScriptRoot -Filter *.cs | ForEach-Object FullName
& "$fw\csc.exe" /nologo /target:winexe /optimize+ "/out:$PSScriptRoot\PinToScreen.exe" $refs $sources
if ($LASTEXITCODE -ne 0) { throw "Compile gagal" }
"OK: $PSScriptRoot\PinToScreen.exe"
