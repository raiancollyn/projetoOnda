#!/usr/bin/env bash
set -euo pipefail

# Sincroniza a pasta de backups do SQLite com um remote do rclone.
# Configuração por ambiente:
#   ONDA_BACKUP_DIR     pasta local dos backups (opcional; tenta autodetectar)
#   ONDA_BACKUP_REMOTE  destino, ex.: gdrive:onda-backups
#   RCLONE_BIN          caminho do rclone (padrão: rclone)

REMOTE="${ONDA_BACKUP_REMOTE:-gdrive:onda-backups}"
RCLONE="${RCLONE_BIN:-rclone}"
SOURCE="${ONDA_BACKUP_DIR:-}"

if [[ -z "${SOURCE}" ]]; then
    SOURCE="$(find /var/lib/pterodactyl/volumes -type d -path '*/data/backups' -print -quit 2>/dev/null || true)"
fi

if [[ -z "${SOURCE}" || ! -d "${SOURCE}" ]]; then
    echo "Pasta de backups do Onda não encontrada. Defina ONDA_BACKUP_DIR." >&2
    exit 1
fi

if ! command -v "${RCLONE}" >/dev/null 2>&1; then
    echo "rclone não encontrado. Instale antes de rodar o backup." >&2
    exit 1
fi

echo "Onda backup: ${SOURCE} -> ${REMOTE}"
exec "${RCLONE}" sync "${SOURCE}" "${REMOTE}" \
    --create-empty-src-dirs \
    --transfers 2 \
    --checkers 4 \
    --retries 3 \
    --low-level-retries 5 \
    --log-level INFO
