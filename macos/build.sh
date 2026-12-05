#!/bin/sh
# Build PinToScreen.app (perlu Xcode atau Command Line Tools).
set -e
cd "$(dirname "$0")"
APP=build/PinToScreen.app
rm -rf build
mkdir -p "$APP/Contents/MacOS"
swiftc -O -swift-version 5 -target arm64-apple-macos14.0 -o "$APP/Contents/MacOS/PinToScreen" Sources/*.swift
cp Info.plist "$APP/Contents/Info.plist"
codesign --force --sign - "$APP"
ditto -c -k --keepParent "$APP" build/PinToScreen-macOS.zip
echo "OK: macos/$APP"
