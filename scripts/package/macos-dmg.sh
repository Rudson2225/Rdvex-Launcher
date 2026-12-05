#!/usr/bin/env bash
# Gera um .dmg (osx-arm64) a partir de um diretório de publish.
# Só roda no macOS (sips, iconutil, hdiutil).
# Uso: scripts/package/macos-dmg.sh [publish-dir] [output-dir]
set -euo pipefail

[[ "$(uname -s)" == "Darwin" ]] || {
  printf 'erro: este script precisa de macOS (sips/iconutil/hdiutil); sistema atual: %s\n' "$(uname -s)" >&2
  exit 1
}

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
source "$script_dir/common.sh"

publish_dir="${1:-$rdvex_root/artifacts/osx-arm64}"
output_dir="${2:-$rdvex_root/artifacts}"
bin_name="Rdvex.Launcher.Desktop"
icon_png="$rdvex_root/apps/launcher/Rdvex.Launcher.Desktop/Assets/icon.png"

[[ -d "$publish_dir" ]] || die "diretório de publish não encontrado: $publish_dir"
publish_dir="$(cd "$publish_dir" && pwd)"
[[ -f "$publish_dir/$bin_name" ]] || die "binário não encontrado: $publish_dir/$bin_name (rode dotnet publish -r osx-arm64 -o $publish_dir)"
appsettings="$(resolve_appsettings "$publish_dir")" || die "appsettings.json não encontrado (nem em $publish_dir nem no projeto)"
[[ -f "$icon_png" ]] || die "ícone não encontrado: $icon_png"

mkdir -p "$output_dir"
output_dir="$(cd "$output_dir" && pwd)"
dmg="$output_dir/Rdvex-Launcher-$rdvex_version-osx-arm64.dmg"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
app="$work/Rdvex Launcher.app"
contents="$app/Contents"
mkdir -p "$contents/MacOS" "$contents/Resources"

# PublishSingleFile não embute as libs nativas (Skia, HarfBuzz...): copiamos o
# diretório de publish inteiro para Contents/MacOS.
cp -a "$publish_dir"/. "$contents/MacOS/"
chmod 0755 "$contents/MacOS/$bin_name"
# Program.cs lê AppContext.BaseDirectory (Contents/MacOS); Resources é o local
# canônico do bundle, então o arquivo fica nos dois.
install -m 0644 "$appsettings" "$contents/MacOS/appsettings.json"
install -m 0644 "$appsettings" "$contents/Resources/appsettings.json"

iconset="$work/icon.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  sips -z "$size" "$size" "$icon_png" --out "$iconset/icon_${size}x${size}.png" >/dev/null
  sips -z "$((size * 2))" "$((size * 2))" "$icon_png" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$contents/Resources/icon.icns"

cat > "$contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key>
  <string>com.rdvex.launcher</string>
  <key>CFBundleName</key>
  <string>Rdvex Launcher</string>
  <key>CFBundleDisplayName</key>
  <string>Rdvex Launcher</string>
  <key>CFBundleExecutable</key>
  <string>$bin_name</string>
  <key>CFBundleIconFile</key>
  <string>icon.icns</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleInfoDictionaryVersion</key>
  <string>6.0</string>
  <key>CFBundleShortVersionString</key>
  <string>$rdvex_version</string>
  <key>CFBundleVersion</key>
  <string>$rdvex_version</string>
  <key>LSMinimumSystemVersion</key>
  <string>11.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
EOF

# App não assinado: em arm64 o macOS exige ao menos assinatura ad-hoc para
# executar; a assinatura "real" (notarização) continua pendente.
codesign --force --deep --sign - "$app"

hdiutil create -volname "Rdvex Launcher" -srcfolder "$app" -ov -format UDZO "$dmg"
printf 'DMG: %s\n' "$dmg"
