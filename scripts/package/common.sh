#!/usr/bin/env bash
# Utilidades compartilhadas pelos scripts de empacotamento.
# Uso: source scripts/package/common.sh
#      scripts/package/common.sh   # imprime a versão resolvida
set -euo pipefail

rdvex_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

# Ordem: VERSION (CI/usuário) > <Version> do Directory.Build.props > 0.1.0.
rdvex_version="${VERSION:-}"
if [[ -z "$rdvex_version" && -f "$rdvex_root/Directory.Build.props" ]]; then
  rdvex_version="$(awk -F'[<>]' '/<Version>/{print $3; exit}' "$rdvex_root/Directory.Build.props")"
fi
rdvex_version="${rdvex_version:-0.1.0}"

die() { printf 'erro: %s\n' "$*" >&2; exit 1; }

# O SDK não copia appsettings.json para o publish (não há CopyToOutputDirectory),
# então caímos para o arquivo do projeto. Lido por Program.cs em BaseDirectory.
resolve_appsettings() {
  local from_publish="$1/appsettings.json"
  local from_project="$rdvex_root/apps/launcher/Rdvex.Launcher.Desktop/appsettings.json"
  if [[ -f "$from_publish" ]]; then
    printf '%s\n' "$from_publish"
  elif [[ -f "$from_project" ]]; then
    printf '%s\n' "$from_project"
  else
    return 1
  fi
}

if [[ "${BASH_SOURCE[0]}" == "$0" ]]; then
  printf '%s\n' "$rdvex_version"
fi
