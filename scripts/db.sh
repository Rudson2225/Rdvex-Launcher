#!/usr/bin/env bash
# Sobe e derruba o PostgreSQL embutido usado em desenvolvimento e no CI.
#
#   scripts/db.sh start     inicializa (uma vez) e sobe
#   scripts/db.sh stop      para o servidor
#   scripts/db.sh status    mostra o estado e a porta
#   scripts/db.sh psql ...  abre um shell psql
#
# A porta 5433 evita colidir com um PostgreSQL do sistema. Os dados ficam em
# .pgdata/ (descartável); o schema de produção é criado por migrações do EF,
# não por este script.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
data_dir="${REDENERD_PGDATA:-$root/.pgdata}"
port="${REDENERD_PGPORT:-5433}"
pg_root="${REDENERD_PG_ROOT:-$root/.toolchain/pg}"
dev_db="${REDENERD_PGDATABASE:-redenerd_dev}"
test_db="${REDENERD_PGTESTDATABASE:-redenerd_test}"

log() { printf '==> %s\n' "$*"; }

die() { printf 'erro: %s\n' "$*" >&2; exit 1; }

pg_bin() {
  if [[ -x "$pg_root/bin/$1" ]]; then
    printf '%s/bin/%s' "$pg_root" "$1"
  elif command -v "$1" >/dev/null 2>&1; then
    command -v "$1"
  else
    die "'$1' não encontrado. Rode scripts/toolchain.sh primeiro."
  fi
}

is_running() {
  [[ -x "$pg_root/bin/pg_ctl" ]] || command -v pg_ctl >/dev/null 2>&1 || return 1
  "$(pg_bin pg_ctl)" -D "$data_dir" status >/dev/null 2>&1
}

cmd_start() {
  if is_running; then
    log "postgresql já rodando na porta $port"
    return 0
  fi

  if [[ ! -s "$data_dir/PG_VERSION" ]]; then
    log "inicializando cluster em $data_dir"
    mkdir -p "$data_dir"
    # trust em loopback: o cluster é descartável e local, e exigir senha aqui
    # só atrapalharia. Nunca exponha essa porta fora de 127.0.0.1.
    "$(pg_bin initdb)" -D "$data_dir" -U postgres --auth=trust --auth-host=trust >/dev/null
  fi

  ensure_databases

  log "subindo na porta $port"
  # Aspas simples em -k: o pg_ctl tokeniza a string de -o e o caminho do
  # repositório pode conter espaços (ex.: "Rede Nerd"). Sem aspas, o caminho é
  # partido ao meio e o servidor nem sobe.
  "$(pg_bin pg_ctl)" -D "$data_dir" -l "$data_dir/server.log" \
    -o "-p $port -h 127.0.0.1 -k '$data_dir'" start >/dev/null

  log "pronto em postgresql://postgres@127.0.0.1:$port/$dev_db"
}

# Cria os bancos que a API e a suíte de integração esperam.
#
# A distribuição Linux do EnterpriseDB traz só os binários de servidor — sem
# psql/createdb — então os bancos são criados em modo single-user, que não precisa
# de cliente nem de servidor no ar. Rodar com o servidor parado é o motivo de esta
# função existir antes do `pg_ctl start`.
#
# O banco de teste é separado do de desenvolvimento de propósito: a suíte trunca
# tabelas, promove contas a SuperAdmin e esgota o contador de bloqueio. Nada
# disso pode encostar nos dados de quem está desenvolvendo.
ensure_databases() {
  for database in "$dev_db" "$test_db"; do
    log "criando banco $database (se ainda não existir)"
    # "already exists" é o resultado esperado numa segunda execução; single-user
    # mode não tem como consultar antes, então o erro é absorvido aqui.
    echo "CREATE DATABASE $database;" \
      | "$(pg_bin postgres)" --single -D "$data_dir" postgres >/dev/null 2>&1 || true
  done

  touch "$data_dir/rn-dbs-ready"
}

cmd_stop() {
  if is_running; then
    "$(pg_bin pg_ctl)" -D "$data_dir" stop -m fast >/dev/null
    log "postgresql parado"
  else
    log "postgresql não está rodando"
  fi
}

cmd_status() {
  if ! command -v "$(pg_bin pg_ctl 2>/dev/null || true)" >/dev/null 2>&1 && [[ ! -x "$pg_root/bin/pg_ctl" ]]; then
    log "postgresql não está instalado; rode scripts/toolchain.sh"
    return 0
  fi

  if is_running; then
    log "rodando na porta $port (dados em $data_dir)"
  else
    log "parado (dados em $data_dir)"
  fi
}

case "${1:-start}" in
  start) cmd_start ;;
  stop) cmd_stop ;;
  status) cmd_status ;;
  psql) shift; "$(pg_bin psql)" -h 127.0.0.1 -p "$port" -U postgres -d "$dev_db" "$@" ;;
  *) die "comando desconhecido: $1 (use start|stop|status|psql)" ;;
esac
