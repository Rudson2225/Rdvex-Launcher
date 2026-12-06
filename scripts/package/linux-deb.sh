#!/usr/bin/env bash
# Gera um .deb (amd64) a partir de um diretório de publish linux-x64.
# Uso: scripts/package/linux-deb.sh [publish-dir] [output-dir]
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
source "$script_dir/common.sh"

publish_dir="${1:-$rdvex_root/artifacts/linux-x64}"
output_dir="${2:-$rdvex_root/artifacts}"
bin_name="Rdvex.Launcher.Desktop"
icon_png="$rdvex_root/apps/launcher/Rdvex.Launcher.Desktop/Assets/icon.png"

[[ -d "$publish_dir" ]] || die "diretório de publish não encontrado: $publish_dir"
publish_dir="$(cd "$publish_dir" && pwd)"
[[ -f "$publish_dir/$bin_name" ]] || die "binário não encontrado: $publish_dir/$bin_name (rode dotnet publish -r linux-x64 -o $publish_dir)"
appsettings="$(resolve_appsettings "$publish_dir")" || die "appsettings.json não encontrado (nem em $publish_dir nem no projeto)"
[[ -f "$icon_png" ]] || die "ícone não encontrado: $icon_png"
command -v dpkg-deb >/dev/null 2>&1 || die "dpkg-deb não encontrado"

mkdir -p "$output_dir"
output_dir="$(cd "$output_dir" && pwd)"
deb="$output_dir/Rdvex-Launcher-$rdvex_version-linux-amd64.deb"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
pkg="$work/rdvex-launcher"

mkdir -p "$pkg/DEBIAN" \
         "$pkg/opt/rdvex-launcher" \
         "$pkg/usr/bin" \
         "$pkg/usr/share/applications" \
         "$pkg/usr/share/icons/hicolor/256x256/apps"

# PublishSingleFile não embute as libs nativas (Skia, HarfBuzz...), então
# instalamos o diretório de publish inteiro em /opt.
cp -a "$publish_dir"/. "$pkg/opt/rdvex-launcher/"
install -m 0644 "$appsettings" "$pkg/opt/rdvex-launcher/appsettings.json"
chmod 0755 "$pkg/opt/rdvex-launcher/$bin_name"
# O CLI headless (sessão 5) também é invocado como "rdvex".
ln -s "/opt/rdvex-launcher/$bin_name" "$pkg/usr/bin/rdvex-launcher"
ln -s "/opt/rdvex-launcher/$bin_name" "$pkg/usr/bin/rdvex"
install -m 0644 "$icon_png" "$pkg/usr/share/icons/hicolor/256x256/apps/rdvex-launcher.png"

cat > "$pkg/usr/share/applications/rdvex-launcher.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Name=Rdvex Launcher
Comment=Launcher do Rdvex
Exec=rdvex-launcher
Icon=rdvex-launcher
Terminal=false
Categories=Game;
EOF

# libicu não é um pacote real no Debian/Ubuntu (só libicuXX); libicu-dev como
# último alternativo garante instalação em versões futuras. libssl3 virou
# libssl3t64 no Ubuntu 24.04+ (transição time_t), por isso as duas opções.
installed_size="$(du -sk "$pkg" | cut -f1)"
cat > "$pkg/DEBIAN/control" <<EOF
Package: rdvex-launcher
Version: $rdvex_version
Section: games
Priority: optional
Architecture: amd64
Installed-Size: $installed_size
Maintainer: Rdvex <rudson159paulo@gmail.com>
Depends: libc6, libgcc-s1, libstdc++6, libssl3 | libssl3t64, libfontconfig1, libfreetype6, libx11-6, libxext6, libxfixes3, libxcursor1, libxrandr2, libxi6, libice6, libsm6, libicu72 | libicu76 | libicu70 | libicu74 | libicu78 | libicu67 | libicu-dev
Description: Launcher desktop do Rdvex
 Instalador grafico do Rdvex para Linux (Avalonia/.NET, distribuicao
 self-contained).
EOF

dpkg-deb --build --root-owner-group "$pkg" "$deb"
printf 'Debian package: %s\n' "$deb"
