#!/usr/bin/env bash
# Gera um AppImage a partir de um diretório de publish linux-x64.
# Uso: scripts/package/linux-appimage.sh [publish-dir] [output-dir]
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

mkdir -p "$output_dir"
output_dir="$(cd "$output_dir" && pwd)"
output="$output_dir/Rdvex-Launcher-$rdvex_version-linux-x64.AppImage"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
appdir="$work/AppDir"

mkdir -p "$appdir/usr/bin" \
         "$appdir/usr/share/applications" \
         "$appdir/usr/share/icons/hicolor/256x256/apps"

# PublishSingleFile não embute as libs nativas (Skia, HarfBuzz...), então o
# AppDir recebe o diretório de publish inteiro, não só o executável.
cp -a "$publish_dir"/. "$appdir/usr/bin/"
install -m 0644 "$appsettings" "$appdir/usr/bin/appsettings.json"
chmod 0755 "$appdir/usr/bin/$bin_name"
install -m 0644 "$icon_png" "$appdir/usr/share/icons/hicolor/256x256/apps/rdvex-launcher.png"

cat > "$appdir/usr/share/applications/rdvex-launcher.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Name=Rdvex Launcher
Comment=Launcher do Rdvex
Exec=Rdvex.Launcher.Desktop
Icon=rdvex-launcher
Terminal=false
Categories=Game;
EOF

# O appimagetool procura o .desktop e o ícone também na raiz do AppDir.
cp "$appdir/usr/share/applications/rdvex-launcher.desktop" "$appdir/rdvex-launcher.desktop"
install -m 0644 "$icon_png" "$appdir/rdvex-launcher.png"
ln -s rdvex-launcher.png "$appdir/.DirIcon"

cat > "$appdir/AppRun" <<'EOF'
#!/bin/sh
here="$(dirname "$(readlink -f "$0")")"
exec "$here/usr/bin/Rdvex.Launcher.Desktop" "$@"
EOF
chmod 0755 "$appdir/AppRun"

# O appimagetool avisa (e pode falhar) com modos como 0764 nas libs nativas.
chmod -R a+rX "$appdir"

# Release fixo (não usar "continuous", que muda sem aviso). O hash é o do asset
# publicado em https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-x86_64.AppImage
appimagetool_url="https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-x86_64.AppImage"
appimagetool_sha256="${APPIMAGETOOL_SHA256-ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0}"

# APPIMAGETOOL já instalado dispensa o download, mas precisa existir e executar.
tool="${APPIMAGETOOL:-$(command -v appimagetool || true)}"
if [[ -n "$tool" ]]; then
  [[ -f "$tool" && -x "$tool" ]] || die "APPIMAGETOOL inválido ou sem permissão de execução: $tool"
else
  [[ -n "$appimagetool_sha256" ]] || die "APPIMAGETOOL_SHA256 vazio: recusando executar appimagetool sem verificação"
  tool="/tmp/appimagetool-x86_64-1.9.1.AppImage"
  if [[ -f "$tool" ]] && ! sha256sum -c --status <<<"$appimagetool_sha256  $tool"; then
    rm -f "$tool"
  fi
  if [[ ! -f "$tool" ]]; then
    if ! curl -fL --retry 3 --retry-delay 2 -o "$tool.part" "$appimagetool_url"; then
      rm -f "$tool.part"
      die "falha ao baixar $appimagetool_url; use APPIMAGETOOL=/caminho/appimagetool"
    fi
    if ! sha256sum -c --status <<<"$appimagetool_sha256  $tool.part"; then
      rm -f "$tool.part"
      die "SHA-256 do appimagetool não confere (esperado: $appimagetool_sha256)"
    fi
    mv "$tool.part" "$tool"
  fi
  chmod +x "$tool"
fi

# O runner do GitHub não tem FUSE; --appimage-extract-and-run é consumido pelo
# runtime do AppImage e não chega ao appimagetool.
run_tool=("$tool")
if [[ "$tool" == *.AppImage ]]; then
  run_tool+=("--appimage-extract-and-run")
fi

( cd "$work" && ARCH=x86_64 VERSION="$rdvex_version" "${run_tool[@]}" "$appdir" "$output" )

chmod +x "$output"
printf 'AppImage: %s\n' "$output"
