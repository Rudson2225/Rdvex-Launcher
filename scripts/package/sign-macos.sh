#!/usr/bin/env bash
# Assina (Developer ID + hardened runtime) e notariza o .dmg do macOS.
# O .app é extraído do DMG, assinado e o DMG é recriado antes do notarytool.
# Segredos: APPLE_CERT_P12 (base64), APPLE_CERT_PASSWORD, APPLE_ID,
#           APPLE_APP_PASSWORD (senha de app), APPLE_TEAM_ID.
# Uso: scripts/package/sign-macos.sh <artefato-ou-dir> [...]
set -euo pipefail

[[ "$(uname -s)" == "Darwin" ]] || {
  printf 'erro: este script precisa de macOS (codesign/notarytool/hdiutil)\n' >&2
  exit 1
}

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
source "$script_dir/common.sh"

[[ $# -gt 0 ]] || die "uso: $0 <artefato-ou-dir> [...]"

for var in APPLE_CERT_P12 APPLE_CERT_PASSWORD APPLE_ID APPLE_APP_PASSWORD APPLE_TEAM_ID; do
  [[ -n "${!var:-}" ]] || die "$var vazio (necessário para assinar/notarizar)"
done
for tool in codesign security xcrun hdiutil openssl ditto; do
  command -v "$tool" >/dev/null 2>&1 || die "$tool não encontrado"
done

files=()
for target in "$@"; do
  [[ -e "$target" ]] || die "não encontrado: $target"
  if [[ -d "$target" ]]; then
    while IFS= read -r -d '' file; do
      files+=("$file")
    done < <(find "$target" -maxdepth 1 -type f -name '*.dmg' -print0)
  else
    files+=("$target")
  fi
done
[[ ${#files[@]} -gt 0 ]] || die "nenhum .dmg em: $*"

work="$(mktemp -d)"
keychain="$work/rdvex-signing.keychain-db"
keychain_password="$(openssl rand -hex 24)"
keychain_created=0
mount_point=""
mounted=0

cleanup() {
  if [[ "$mounted" == 1 ]]; then
    hdiutil detach "$mount_point" -quiet >/dev/null 2>&1 || true
  fi
  if [[ "$keychain_created" == 1 ]]; then
    security delete-keychain "$keychain" >/dev/null 2>&1 || true
  fi
  rm -rf "$work"
}
trap cleanup EXIT

security create-keychain -p "$keychain_password" "$keychain"
keychain_created=1
security set-keychain-settings -lut 21600 "$keychain"
security unlock-keychain -p "$keychain_password" "$keychain"

if ! printf '%s' "$APPLE_CERT_P12" | openssl base64 -d > "$work/cert.p12" 2>"$work/base64.err"; then
  cat "$work/base64.err" >&2
  die "APPLE_CERT_P12 não é base64 válido"
fi
security import "$work/cert.p12" -k "$keychain" -P "$APPLE_CERT_PASSWORD" -T /usr/bin/codesign \
  || die "falha ao importar APPLE_CERT_P12 (senha errada ou p12 inválido?)"
security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k "$keychain_password" "$keychain" >/dev/null

# codesign procura a identidade na search list do usuário; a keychain temporária
# entra na frente e as originais continuam disponíveis.
original_keychains=()
while IFS= read -r line; do
  original_keychains+=("$line")
done < <(security list-keychains -d user | sed -e 's/^ *//' -e 's/"//g')
security list-keychains -d user -s "$keychain" "${original_keychains[@]}"

identity="Developer ID Application"
security find-identity -v -p codesigning "$keychain" | grep -F "$identity" >/dev/null \
  || die "certificado '$identity' não encontrado no p12"

# shortcut: hardened runtime sem entitlements de JIT; valide com um certificado
# real e, se o app não abrir, adicione --entitlements com allow-jit do .NET.
for dmg in "${files[@]}"; do
  mount_point="$work/mnt-$(basename "$dmg" .dmg)"
  mkdir -p "$mount_point"
  hdiutil attach -nobrowse -readonly -mountpoint "$mount_point" "$dmg" >/dev/null
  mounted=1

  app_src="$(find "$mount_point" -maxdepth 1 -name '*.app' -print -quit)"
  [[ -n "$app_src" ]] || die "nenhum .app dentro de $dmg"
  app="$work/$(basename "$app_src")"
  ditto "$app_src" "$app"

  hdiutil detach "$mount_point" -quiet >/dev/null
  mounted=0

  codesign --force --deep --options runtime --sign "$identity" "$app"
  codesign --verify --deep --strict "$app"
  hdiutil create -volname "Rdvex Launcher" -srcfolder "$app" -ov -format UDZO "$dmg" >/dev/null
  printf 'assinado: %s\n' "$dmg"

  xcrun notarytool submit "$dmg" \
    --apple-id "$APPLE_ID" \
    --password "$APPLE_APP_PASSWORD" \
    --team-id "$APPLE_TEAM_ID" \
    --wait
  xcrun stapler staple "$dmg"
  printf 'notarizado: %s\n' "$dmg"
done
