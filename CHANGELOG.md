# Changelog

Todas as mudanças relevantes ficam aqui. O formato segue
[Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/) e o projeto usa
versionamento semântico quando publica apps.

## [Não publicado]

### Adicionado

- Presets **Jogo** (720p60, 8 Mbps, H.264) e **Jogo HD** (1080p60, 12 Mbps, H.264).
- Detecção de encoder H.264 em hardware no codec Automático, com fallback para o padrão do navegador.
- Camadas explícitas de screen share no LiveKit e qualidade adaptativa por tile (miniaturas em camada menor).
- Diagnóstico no palco para quem transmite: resolução, FPS, bitrate, codec e limitação (CPU/banda).
- Prévia local da própria tela oculta por padrão, com botão **Mostrar transmissão**.
- Pausa dos vídeos do palco quando a aba/janela está oculta ou minimizada e quando o PiP está ativo, com placeholder e botão para fechar o PiP.
- Reações rápidas na sala, com animação e anúncio para leitores de tela.
- Levantar a mão por participante, com indicador no painel de pessoas.
- Qualidade da conexão por participante (LiveKit e mesh via WebRTC stats).
- Bloqueio de novas entradas na sala e "silenciar todos" para o administrador.
- Envio de arquivos no chat (até 1 GB por arquivo) com prévia de imagens e
  download; os arquivos são apagados junto com a sala.
- Visualizador de anexos in-app (lightbox) com download, zoom/arraste para
  imagens, player para áudio e vídeo, prévia de PDF e de arquivos de texto.
- Prévia no cliente de documentos **DOCX** (docx-preview + JSZip) e planilhas
  **XLSX/XLS/ODS** (SheetJS), com scripts carregados sob demanda e sem
  processamento no servidor; `.pptx` e `.doc` antigos mostram o cartão de
  download.
- Correção: no Onda Desktop, clicar em um anexo não abre mais o navegador
  externo (que não tinha o cookie da sala e mostrava "Arquivo não encontrado").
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
- A prioridade padrão da tela para novos usuários passou de **Texto e nitidez**
  para **Movimento e fluidez** (preset Equilibrada e Personalizada). Quem já
  tinha preferência salva com "Texto e nitidez" continua com ela.
- Diálogo de qualidade compacto: presets em uma linha (Jogo com opção HD),
  Personalizada como atalho, status em linha única, ajustes avançados
  recolhíveis, resumo do preset, ajuda em "Detalhes" e rodapé fixo.

## [0.2.19] - 2026-12-05

- Handoff para Onda Desktop e Android, com token de uso único.
- LiveKit como provedor padrão de mídia.
- Backup automático do SQLite com retenção configurável.
