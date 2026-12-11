#!/usr/bin/env bash
# Compila VideoWallpaper.exe da WSL con csc.exe di .NET Framework 4 (nessun SDK da installare).
# Uso: ./build.sh [cartella-destinazione-Windows, default /mnt/c/Users/Public/vwproto]
set -euo pipefail
cd "$(dirname "$0")"
OUT="${1:-/mnt/c/Users/Public/vwproto}"
mkdir -p "$OUT"
F='C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
/mnt/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe /nologo /target:winexe /platform:x64 \
  /win32manifest:"$(wslpath -w src/app.manifest)" /win32icon:"$(wslpath -w src/app.ico)" \
  /resource:"$(wslpath -w src/app.ico)",app.ico \
  /out:"$(wslpath -w "$OUT")\\VideoWallpaper.exe" \
  /r:"$F\\WPF\\PresentationCore.dll" /r:"$F\\WPF\\PresentationFramework.dll" /r:"$F\\WPF\\WindowsBase.dll" \
  /r:"$F\\System.Xaml.dll" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll \
  "$(wslpath -w src/VideoWallpaper.cs)" "$(wslpath -w src/Library.cs)" "$(wslpath -w src/Remote.cs)" "$(wslpath -w src/Site.cs)" | tr -d '\r'
echo "ok: $OUT/VideoWallpaper.exe"
