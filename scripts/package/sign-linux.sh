#!/usr/bin/env bash
# Assina artefatos Linux com GPG:
#   *.AppImage -> <arquivo>.asc (assinatura destacada, armor)
#   *.deb      -> dpkg-sig "builder" (embutida) se disponível; senão <arquivo>.asc
# Segredos: GPG_PRIVATE_KEY (base64 da chave privada), GPG_PASSPHRASE (opcional).
# Uso: scripts/package/sign-linux.sh <artefato-ou-dir> [...]
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
source "$script_dir/common.sh"

[[ $# -gt 0 ]] || die "uso: $0 <artefato-ou-dir> [...]"
[[ -n "${GPG_PRIVATE_KEY:-}" ]] || die "GPG_PRIVATE_KEY vazio (esperado base64 da chave privada GPG)"
command -v gpg >/dev/null 2>&1 || die "gpg não encontrado"

work="$(mktemp -d)"
gnupg_home="$work/gnupg"
mkdir -m 700 "$gnupg_home"
# Keyring temporário: a chave importada não fica no ~/.gnupg do runner.
export GNUPGHOME="$gnupg_home"

cleanup() {
  gpgconf --homedir "$gnupg_home" --kill all >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT

if ! printf '%s' "$GPG_PRIVATE_KEY" | base64 --decode | gpg --batch --import >/dev/null 2>"$work/import.err"; then
  cat "$work/import.err" >&2
  die "falha ao importar GPG_PRIVATE_KEY (esperado base64 de chave privada GPG; confira o secret)"
fi

key_id="$(gpg --batch --with-colons --list-secret-keys | awk -F: '$1 == "sec" { print $5; exit }')"
[[ -n "$key_id" ]] || die "nenhuma chave secreta no keyring após importar GPG_PRIVATE_KEY"

sign_args=(--batch --yes --armor --detach-sign --local-user "$key_id")
if [[ -n "${GPG_PASSPHRASE:-}" ]]; then
  # --passphrase-file evita expor a senha em argv; some junto com o $work.
  printf '%s' "$GPG_PASSPHRASE" > "$work/passphrase"
  chmod 600 "$work/passphrase"
  sign_args+=(--pinentry-mode loopback --passphrase-file "$work/passphrase")
else
  # Sem senha no ambiente não há pinentry no runner: falha na hora em vez de
  # esperar o timeout do gpg-agent.
  sign_args+=(--pinentry-mode error)
fi

# Assina um arquivo inócuo: valida chave/senha cedo e deixa a passphrase no
# cache do gpg-agent, que é o único jeito de o dpkg-sig usá-la sem flags.
printf 'rdvex\n' > "$work/prime"
gpg "${sign_args[@]}" --output "$work/prime.asc" "$work/prime" \
  || die "falha ao assinar com a chave $key_id (senha errada? GPG_PASSPHRASE ausente?)"

files=()
for target in "$@"; do
  [[ -e "$target" ]] || die "não encontrado: $target"
  if [[ -d "$target" ]]; then
    while IFS= read -r -d '' file; do
      files+=("$file")
    done < <(find "$target" -maxdepth 1 -type f \( -name '*.AppImage' -o -name '*.deb' \) -print0)
  else
    files+=("$target")
  fi
done
[[ ${#files[@]} -gt 0 ]] || die "nenhum .AppImage/.deb em: $*"

sign_detached() {
  gpg "${sign_args[@]}" --output "$1.asc" "$1"
  printf 'assinatura: %s\n' "$1.asc"
}

for file in "${files[@]}"; do
  case "$file" in
    *.AppImage)
      sign_detached "$file"
      ;;
    *.deb)
      # dpkg-sig embute a assinatura no .deb e é o que desbloqueia o upgrade
      # "dpkg-sig --verify". Ele é legado e pode falhar com gpg2: nesse caso
      # caímos para .asc, que o apt NÃO valida.
      if command -v dpkg-sig >/dev/null 2>&1 && dpkg-sig --sign builder -k "$key_id" "$file"; then
        printf 'assinatura: %s (dpkg-sig builder)\n' "$file"
      else
        printf 'aviso: .deb assinado apenas como .deb.asc; apt não valida esse formato (assinatura embutida requer dpkg-sig)\n' >&2
        sign_detached "$file"
      fi
      ;;
    *)
      die "tipo não suportado: $file (esperado .AppImage ou .deb)"
      ;;
  esac
done

printf 'GPG: %d artefato(s) assinado(s) com a chave %s\n' "${#files[@]}" "$key_id"
