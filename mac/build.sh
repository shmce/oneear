#!/bin/bash
# Builds OneEar.app, puts it in your Applications folder and opens it.
set -euo pipefail
cd "$(dirname "$0")"

if ! xcode-select -p >/dev/null 2>&1; then
    echo "Apple's free build tools are missing. Run: xcode-select --install"
    exit 1
fi

app_path="$HOME/Applications/OneEar.app"
mkdir -p "$app_path/Contents/MacOS"

swiftc -O -swift-version 5 -parse-as-library \
    -target "$(uname -m)-apple-macos14.2" \
    -o "$app_path/Contents/MacOS/OneEar" \
    Sources/*.swift

cp -X Info.plist "$app_path/Contents/Info.plist"
codesign --force --sign - "$app_path"

# macOS ties Accessibility access to one exact build, so clear the entry left by the previous one.
tccutil reset Accessibility local.oneear.mac >/dev/null 2>&1 || true

if pkill -x OneEar; then
    sleep 1
fi

open "$app_path"
echo "OneEar is running. Look for the headphones icon in the menu bar."
