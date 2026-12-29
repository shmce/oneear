#!/bin/bash
# Builds OneEar.app, puts it in your Applications folder and opens it.
set -euo pipefail
cd "$(dirname "$0")"

app_path="$HOME/Applications/OneEar.app"
signing_name="OneEar Local Signing"

if ! xcode-select -p >/dev/null 2>&1; then
    echo "Apple's free build tools are missing. Run: xcode-select --install"
    exit 1
fi

has_signing_certificate() {
    security find-identity -p codesigning | grep -F "$signing_name" >/dev/null
}

# macOS remembers permissions by who signed an app. Signing every build with the same
# certificate, which stays in this Mac's keychain, keeps those permissions after an update.
create_signing_certificate() (
    work_folder="$(mktemp -d)"
    trap 'rm -rf "$work_folder"' EXIT

    cat > "$work_folder/certificate.conf" <<EOF
[req]
distinguished_name = name
x509_extensions = extensions
prompt = no
[name]
CN = $signing_name
[extensions]
basicConstraints = critical,CA:false
keyUsage = critical,digitalSignature
extendedKeyUsage = critical,codeSigning
EOF

    password="$(/usr/bin/openssl rand -hex 16)"
    /usr/bin/openssl req -x509 -newkey rsa:2048 -nodes -sha256 -days 3650 \
        -config "$work_folder/certificate.conf" \
        -keyout "$work_folder/key.pem" -out "$work_folder/certificate.pem" 2>/dev/null
    /usr/bin/openssl pkcs12 -export -name "$signing_name" -passout "pass:$password" \
        -inkey "$work_folder/key.pem" -in "$work_folder/certificate.pem" -out "$work_folder/identity.p12"
    security import "$work_folder/identity.p12" -P "$password" -T /usr/bin/codesign >/dev/null
)

sign_app() {
    if ! has_signing_certificate; then
        create_signing_certificate || true
    fi

    if has_signing_certificate && codesign --force --sign "$signing_name" "$app_path"; then
        return
    fi

    echo "Could not use the signing certificate, so macOS will ask for permissions again after each update."
    codesign --force --sign - "$app_path"
}

read_app_identity() {
    codesign -d -r- "$app_path" 2>/dev/null || true
}

previous_identity="$(read_app_identity)"
mkdir -p "$app_path/Contents/MacOS" "$app_path/Contents/Resources"

swiftc -O -swift-version 5 -parse-as-library \
    -target "$(uname -m)-apple-macos14.2" \
    -o "$app_path/Contents/MacOS/OneEar" \
    Sources/*.swift

cp -X Info.plist "$app_path/Contents/Info.plist"
cp -X OneEar.icns "$app_path/Contents/Resources/OneEar.icns"
sign_app

# Accessibility access given to a differently signed build no longer works, so clear it and let macOS ask again.
if [ "$(read_app_identity)" != "$previous_identity" ]; then
    tccutil reset Accessibility local.oneear.mac >/dev/null 2>&1 || true
fi

if pkill -x OneEar; then
    sleep 1
fi

open "$app_path"
echo "OneEar is running. Look for the headphones icon in the menu bar."
