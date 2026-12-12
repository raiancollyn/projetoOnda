# Changelog

Todas as mudanças relevantes ficam aqui. O formato segue
[Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/) e o projeto usa
versionamento semântico quando publica apps.

## [Não publicado]

### Adicionado

- Reações rápidas na sala, com animação e anúncio para leitores de tela.
- Levantar a mão por participante, com indicador no painel de pessoas.
- Qualidade da conexão por participante (LiveKit e mesh via WebRTC stats).
- Bloqueio de novas entradas na sala e "silenciar todos" para o administrador.
- Envio de arquivos no chat (até 1 GB por arquivo) com prévia de imagens e
  download; os arquivos são apagados junto com a sala.
- Limpeza automática de identidades de convidados após 90 dias.
- Atalhos de teclado da sala: `M` microfone, `V` câmera, `C` chat e `H` mão.
- Preferência `prefers-reduced-motion` respeitada em toda a interface.
- `SECURITY.md`, `CONTRIBUTING.md`, templates de issue/PR, CODEOWNERS,
  Dependabot e `gitleaks` no CI.

### Alterado

- Mensagens de chat agora suportam anexos, mantendo o limite de armazenamento
  por sala.
- HSTS passou de 30 dias para 1 ano (`max-age=31536000`) no app, no Nginx e no
  Caddy.

## [0.2.19] - 2026-12-05

- Handoff para Onda Desktop e Android, com token de uso único.
- LiveKit como provedor padrão de mídia.
- Backup automático do SQLite com retenção configurável.
