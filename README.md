# Onda

Uma sala de conversa completa no navegador: **voz, webcam, compartilhamento de tela e chat**, construída com **Blazor Server**, com dois modos de mídia:

- **Mesh/P2P** para desenvolvimento e salas pequenas (até 8 pessoas).
- **LiveKit SFU** para o pacote de produção, com capacidade configurável (25 pessoas por padrão), qualidade de tela ajustável e TURN empacotado no Docker Compose.

O usuário recebe um nome aleatório ao entrar (por exemplo, `Convidado 482`), pode trocá-lo, criar salas abertas ou protegidas por senha e entrar por uma listagem ou link. Enquanto uma sala tem usuários, metadados e chat ficam em **SQLite**; ao sair a última pessoa, a sala e todo o histórico são apagados.

## Demonstração

**[Abrir o Onda — https://onda.dpbr.net](https://onda.dpbr.net)**

| Home clara | Home escura |
| --- | --- |
| ![Página inicial do Onda no tema claro](docs/screenshots/home-light.png) | ![Página inicial do Onda no tema escuro](docs/screenshots/home-dark.png) |

| Sala com duas pessoas | Sala no tema escuro |
| --- | --- |
| ![Sala de demonstração com chat e participantes](docs/screenshots/room-light.png) | ![Sala de demonstração no tema escuro](docs/screenshots/room-dark.png) |

<p align="center">
  <img src="docs/screenshots/home-mobile.png" width="320" alt="Página inicial do Onda no celular" />
  <br />
  <sub>Home responsiva em 390 px.</sub>
</p>

> **App desktop para Windows:** [Onda Desktop](https://github.com/raiancollyn/ondaDesktop) — instalador NSIS, captura WGC, áudio por aplicativo e auto-update. As releases ainda não são assinadas.
>
> **Baixar os aplicativos:** a página [`/baixar`](https://onda.dpbr.net/baixar) mostra a versão atual, o tamanho, o checksum e as instruções de instalação para Windows e Android.

## Rodando localmente

Pré-requisitos: **.NET SDK 10** (o projeto fixa `net10.0` e o SDK em `global.json`).

```powershell
cd Onda
dotnet run
```

Abra **http://localhost:5062**. Para testar o modo SFU localmente, veja [`deploy/README.md`](deploy/README.md#sem-docker--desenvolvimento-local); basicamente:

```powershell
# terminal 1: LiveKit de desenvolvimento
docker run --rm -p 7880:7880 -p 7881:7881 -p 7882:7882/udp `
  livekit/livekit-server:v1.13.11 --dev --bind 0.0.0.0

# terminal 2
cd Onda
dotnet run --launch-profile sfu
```

> Microfone, câmera e compartilhamento de tela exigem **HTTPS ou localhost**. Em outro dispositivo da rede, use HTTPS (o perfil `https` do projeto, um proxy reverso ou o Caddy do pacote Docker).

## O que está pronto

- **Identidade de convidado**: nome aleatório por sessão e edição de nome na página inicial e dentro da sala.
- **Salas ao vivo**: listagem apenas de salas com pessoas conectadas, busca e atualização em tempo real.
- **Criação de sala**: nome + privacidade aberta ou com senha; o criador entra automaticamente sem redigitar a própria senha.
- **Link compartilhável** (`/sala/codigo`): salas com senha exibem a tela de entrada protegida antes do acesso.
- **Chamadas**:
  - mesh WebRTC no modo padrão;
  - **LiveKit SFU** quando configurado, com tokens assinados no servidor e capacidade maior.
- **Microfone**: ativação com permissão, mute/retomada e detecção local de fala.
- **Indicador de fala** sincronizado nos avatares e na lista de pessoas.
- **Webcam e tela**: um compartilhamento de vídeo por pessoa, com destaque no palco e clique para ampliar/voltar à grade.
- **Câmera no celular**: quando o aparelho expõe mais de uma câmera, a sala permite escolher entre frontal e traseira; a lanterna aparece quando o navegador e a câmera suportam `torch`.
- **Aplicativos**: a home oferece o instalador do **Onda Desktop** em `/download/desktop` (resolvido para a última release do GitHub) e a instalação como **web app/PWA** pelo navegador, com manifest, service worker, ícone próprio e cache offline.
- **Atalho de instalação na sala**: o topo da sala mostra as opções certas para o contexto — navegador desktop (web app + executável), web app instalado no desktop (só executável), navegador mobile (só web app) e web app instalado no mobile (nenhum botão); dentro do app desktop o botão não aparece.
- **Abrir no Onda Desktop**: no navegador desktop, a sala oferece `onda://sala/<codigo>` para abrir direto no executável instalado, com um link separado para baixar o instalador caso o app ainda não esteja instalado. Ao abrir, um token de uso único transfere nome, avatar e posse da sala para a sessão do desktop; o link expira em cinco minutos e só pode ser usado uma vez.
- **Controles durante a transmissão**: com a tela compartilhada, dá para **trocar a tela** e **silenciar/reativar o áudio da tela** sem encerrar a chamada; o botão **Parar** continua sendo o encerramento explícito.
- **Tela cheia**: a sala inteira ou uma tela/webcam individual pode ocupar o monitor; os overlays de mídia somem após 3 s sem movimento do mouse ou quando ele sai de cima da imagem, e voltam ao passar o mouse ou tocar.
- **Áudio da tela**: quando o navegador fornece a faixa, é publicada separadamente. O Firefox não captura áudio de tela; o app avisa no modal de qualidade e ao iniciar o compartilhamento.
- **Volume individual**: sliders por participante para voz e áudio de tela, com mute; ao assistir à tela de outra pessoa, o volume e o mute do áudio da tela também ficam disponíveis no próprio palco.
- **Qualidade do compartilhamento de tela**:
  - presets **Fluida**, **Jogo**, **Jogo HD**, **Equilibrada**, **Nítida** e **Personalizada**;
  - resolução (720p, 1080p, 1440p, 4K quando detectado);
  - taxa de quadros (15, 24, 30, 60 fps ou o máximo detectado);
  - bitrate (1 a 20 Mbps);
  - codec preferido (Automático — detecta H.264 em hardware pela GPU e cai no padrão VP8/VP9 se não houver —, VP8, VP9, H.264 ou AV1);
  - prioridade para texto/nitidez ou movimento/fluidez (novos usuários começam em **Movimento e fluidez**; **Texto e nitidez** continua no preset Nítida e em Personalizada).
- **Qualidade da câmera**: perfil separado, com resolução, FPS e bitrate próprios. Alterar a tela não muda a câmera.
- **Detecção de limites**: a câmera informa `getCapabilities()` (resolução, FPS, lanterna e câmeras) depois da permissão; a tela usa uma estimativa antes da captura e os `getSettings()` reais depois que o usuário escolhe a fonte. As opções são filtradas pelo máximo detectado, com fallback quando o navegador não expõe as capacidades.
- **Chat em tempo real**: histórico persistido em SQLite, mensagens de sistema, badge de não lidas, Enter para enviar e Shift+Enter para quebrar linha.
- **Arquivos no chat**: envio de qualquer tipo de arquivo até **1 GB por arquivo**, com prévia de imagens, download autenticado e limite de 5 GB/50 arquivos por sala. O arquivo fica no disco fora do SQLite e é apagado junto com a sala (mesma janela de 30 minutos).
- **Visualizador de anexos no app**: clicar em um anexo abre uma lightbox dentro do próprio Onda (inclusive no Desktop, sem abrir o navegador externo), com download. Imagens têm zoom (botões, roda do mouse, pinça, duplo clique), arrastar e ajustar à tela; áudio e vídeo tocam no player nativo; PDF abre no visualizador e textos (txt, csv, json, md, xml) aparecem com prévia. **DOCX** e **planilhas (xlsx, xls, ods)** são renderizados no próprio navegador com `docx-preview`/JSZip e SheetJS, carregados sob demanda — sem processamento no servidor. Outros formatos (como pptx/doc antigos) mostram um cartão com a opção de baixar. O endpoint só serve inline tipos seguros (`?inline=1`); HTML/SVG continuam apenas como download. Licenças em [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).
- **Reações e mão levantada**: reações rápidas com animação e anúncio para leitor de tela; a mão levantada aparece no painel de pessoas e no dock.
- **Prévia local e economia de processamento**: ao compartilhar tela, o palco mostra "Você está transmitindo sua tela" com botão **Mostrar transmissão** (a prévia só é renderizada se você pedir); vídeos do palco pausam com a aba/janela oculta ou minimizada e enquanto o PiP está ativo; miniaturas recebem camada menor de vídeo.
- **Diagnóstico da transmissão**: para quem compartilha tela, o palco mostra resolução, FPS, bitrate, codec e se o encoder está limitado por CPU ou banda.
- **Qualidade da conexão**: cada participante reporta excelente/boa/ruim a partir dos eventos do LiveKit ou das estatísticas WebRTC no mesh, com indicador no painel de pessoas.
- **Controles do administrador**: bloquear a entrada de novas pessoas e silenciar todos os microfones, pelo menu ou pelas configurações da sala.
- **Acessibilidade**: `aria-live` para entradas, saídas, mãos e anúncios; foco preso nos diálogos; atalhos `M` (microfone), `V` (câmera), `C` (chat) e `H` (mão) fora de campos de texto; `prefers-reduced-motion` respeitado.
- **Ciclo de vida da sala**: ao clicar em **Sair**, a última pessoa apaga a sala, a senha e todo o histórico. Se a aba for fechada ou recarregada, há uma janela curta de 30 s para reentrar; depois o janitor apaga tudo.
- **Presença confiável**: heartbeat no servidor e saída imediata via beacon ao fechar a aba.
- **Interface responsiva**: landing page, gate de senha, sala em duas colunas e painel deslizante no celular.
- **Tema claro e escuro**: na primeira visita o site segue `prefers-color-scheme`; o controle de tema no cabeçalho da home, da sala e do gate oferece **Claro**, **Escuro** e **Sistema**. A escolha manual fica em `localStorage`; escolher **Sistema** remove a preferência e volta a acompanhar o tema do sistema. O tema é aplicado antes do CSS carregar (sem flash) e vale para todas as páginas e componentes. Mudanças do sistema são seguidas ao vivo enquanto a preferência for **Sistema**.
- **Deploy**:
  - [`Dockerfile`](Dockerfile) e [`deploy/docker-compose.yml`](deploy/docker-compose.yml) com app + LiveKit + Coturn;
  - overlay de TLS com Caddy;
  - **HSTS de 1 ano** (`max-age=31536000`) no app, no Nginx e no Caddy;
  - **egg do app** no Pterodactyl (compila no primeiro boot);
  - **egg do LiveKit** separado no Pterodactyl;
  - opção de LiveKit standalone em container ([`deploy/livekit/`](deploy/livekit/)).

## Armazenamento e retenção

| Configuração | Padrão | Efeito |
| --- | --- | --- |
| `Storage__DatabasePath` | `Data/onda.db` | Banco SQLite com salas, mensagens, visitas, banimentos e identidades |
| `Storage__Attachments__Directory` | `attachments` ao lado do banco | Pasta dos arquivos do chat |
| `Storage__Attachments__MaxFileBytes` | `1073741824` (1 GB) | Limite por arquivo |
| `Storage__Attachments__MaxRoomBytes` | `5368709120` (5 GB) | Limite total por sala |
| `Storage__Attachments__MaxTotalBytes` | `53687091200` (50 GB) | Limite do serviço inteiro, somando todas as salas |
| `Storage__Attachments__MaxFilesPerRoom` | `50` | Quantidade de arquivos por sala |
| `Storage__GuestIdentityTtlDays` | `90` | Dias até a identidade anônima ser apagada; `0` desliga |

O proxy precisa aceitar o mesmo limite. O exemplo de nginx já traz
`client_max_body_size 1024m` e `proxy_request_buffering off`; sem isso o upload
de 1 GB falha com 413 antes de chegar ao app. Se houver CDN na frente (por
exemplo, Cloudflare), o plano também precisa permitir 1 GB — o plano gratuito
do Cloudflare limita o corpo a 100 MB, então mantenha o domínio sem proxy de
CDN ou use um plano que aceite o tamanho.

Arquivos, mensagens, visitas e banimentos são apagados juntos quando a sala
vazia expira. O backup do SQLite não inclui a pasta de anexos: para uma cópia
completa, copie também o diretório de anexos.

## Qualidade da transmissão

Abra o botão **Qualidade** no cabeçalho da sala. As preferências ficam no navegador (`localStorage`) e são aplicadas ao compartilhamento de tela.

| Preset | Captura | Bitrate | Indicado para |
|---|---:|---:|---|
| Fluida | 720p · 60 fps | 4 Mbps | Vídeo, animações e movimento |
| Jogo | 720p · 60 fps | 8 Mbps | Jogos e movimento (H.264 em hardware) |
| Jogo HD | 1080p · 60 fps | 12 Mbps | Jogos em 1080p (H.264 em hardware) |
| Equilibrada | 1080p · 30 fps | 5 Mbps | Uso geral (padrão: movimento/fluidez) |
| Nítida | 1440p · 30 fps | 9 Mbps | Texto, código e detalhes |
| Personalizada | escolha livre | 1–20 Mbps | Ajuste fino |

Também é possível escolher codec e prioridade de conteúdo. Observações:

- No modo **SFU**, ao salvar com uma tela ativa, resolução/FPS/bitrate/prioridade são aplicados na hora no capture e no sender, sem republicar a faixa e sem interromper quem está assistindo. O codec é definido na publicação e passa a valer no próximo compartilhamento.
- No SFU, quem assiste pede a camada de maior resolução para compartilhamentos de tela, priorizando texto legível; isso pode aumentar o consumo de banda.
- No modo **mesh**, a resolução, o FPS e o bitrate também podem ser reaplicados a um compartilhamento ativo; a preferência de codec é negociada em novas conexões (entrar novamente na sala).
- A disponibilidade de codecs depende do navegador e do servidor; se o preferido não for compatível, pode haver fallback.
- **Trocar tela** captura a nova fonte antes de substituir a antiga; se o usuário cancelar o seletor, a transmissão atual continua. O áudio da tela mantém o estado de mudo ao trocar.
- **Firefox** não implementa áudio em `getDisplayMedia`; nesse navegador o vídeo é compartilhado sem som e o app mostra um aviso. Use Chrome/Edge quando o conteúdo tiver áudio.
- 60 fps + 1440p + bitrate alto consomem mais CPU, banda e bateria. Se a qualidade cair, prefira Fluida ou Equilibrada.
- Em telas com muito texto, 30 fps e prioridade “Texto e nitidez” costumam dar um resultado mais legível do que 60 fps com bitrate baixo.

## Testes

Os testes ficam em `Onda.Tests` (xUnit) e cobrem os serviços e a camada HTTP.

```powershell
dotnet test Onda.Tests\Onda.Tests.csproj
```

O smoke test de interface fica em `Onda.E2E` (Playwright + xUnit). Ele sobe o app real e cobre:

- criar uma sala aberta, enviar uma mensagem no chat e sair;
- criar uma sala com senha, entrar com um segundo navegador (outro cookie de convidado), conferir a presença, trocar mensagem e confirmar que a saída remove o participante;
- errar a senha, ver o erro do gate e entrar em seguida com a senha correta;
- cinco clientes no mesmo IP/NAT, com entrada, presença e chat entre todos;
- contrato de `window.onda` (todos os métodos usados pelo Blazor continuam expostos) e alternância de tema claro/escuro;
- provider LiveKit real: inicialização, room conectada, microfone, câmera, tela, segundo participante e chat;
- moderação: expulsão, banimento com bloqueio de reentrada e transferência de administração;
- reconexão: o convidado fica offline, volta e a sala/presença são restauradas;
- handoff: o token do app desktop abre a sala sem pedir a senha e mantém o nome, inclusive no Onda Desktop instalado e no APK Android;
- matriz Android: chat, microfone, background/resume e rotação no emulador e no aparelho físico;
- arquivos no chat: upload, prévia/download autenticado e limite de tamanho;
- controles do administrador: bloquear a entrada e silenciar todos;
- reações, mão levantada e qualidade de conexão;
- fluxo principal em Chromium, Firefox e WebKit;
- microfone, câmera e compartilhamento de tela no mesh e no LiveKit, com dispositivos falsos;
- acessibilidade axe nos diálogos do dono (administração de participante, qualidade, notificações, banimentos e configurações).

```powershell
dotnet build Onda.E2E\Onda.E2E.csproj -c Debug
dotnet test Onda.E2E\Onda.E2E.csproj -c Debug --no-build
```

O cenário LiveKit só roda quando `ONDA_LIVEKIT_URL` está definido; sem a variável ele é marcado como ignorado. Para testar localmente:

```powershell
docker run --rm -d --name onda-livekit `
  -p 7880:7880 -p 7881:7881 `
  -e "LIVEKIT_KEYS=devkey: devsecret-0123456789abcdef0123456789" `
  livekit/livekit-server:v1.13.11

$env:ONDA_LIVEKIT_URL = "ws://127.0.0.1:7880"
$env:ONDA_LIVEKIT_API_KEY = "devkey"
$env:ONDA_LIVEKIT_API_SECRET = "devsecret-0123456789abcdef0123456789"
dotnet test Onda.E2E\Onda.E2E.csproj -c Debug --no-build
```

No CI, o workflow `Testes` sobe esse mesmo container como serviço e exporta as variáveis. A suíte E2E roda em série para evitar disputa de CPU entre navegadores e mídia. O workflow `Cross-browser` roda o fluxo principal em Chromium, Firefox e WebKit usando Ubuntu 24.04 e Playwright 1.55.0. Para repetir localmente:

```powershell
powershell -ExecutionPolicy Bypass -File Onda.E2E\bin\Debug\net10.0\playwright.ps1 install firefox webkit
$env:ONDA_E2E_CROSS_BROWSER = "1"
dotnet test Onda.E2E\Onda.E2E.csproj -c Debug --no-build
```

### Handoff com os apps reais

O handoff no **Onda Desktop instalado** roda só no Windows e exige o app fechado:

```powershell
$env:ONDA_DESKTOP_EXE = "$env:LOCALAPPDATA\Programs\onda-desktop\Onda.exe"
dotnet test Onda.E2E\Onda.E2E.csproj -c Debug --no-build --filter HandoffOpensInstalledDesktopApp
```

O teste abre uma sala com senha no navegador, gera o link `onda://...` e inicia o `Onda.exe` com depuração remota. Ele confirma que o app entra sem o gate, mantém o nome e envia uma mensagem no chat. Ao terminar, encerra o processo.

O teste Android realiza de verdade handoff, chat, microfone, background/resume e rotação. O Windows testa handoff e chat no app instalado. Captura de tela nativa, PiP e auto-update ainda exigem interação com seletores/updater do sistema e permanecem manuais.

O handoff no **Android** exige o APK instalado e um device/emulador autorizado:

```powershell
$env:ONDA_ANDROID_SERIAL = "emulator-5556"
$env:ONDA_ADB_EXE = "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe"
dotnet test Onda.E2E\Onda.E2E.csproj -c Debug --no-build --filter HandoffOpensRoomInAndroidApp
```

Ele cria uma sala com senha em produção, dispara o deep link `onda://sala/...` e confere no `uiautomator` que a sala abriu sem pedir senha. Um aparelho físico precisa aceitar o diálogo de autorização USB do adb antes.

A matriz funcional roda com:

```powershell
dotnet test Onda.E2E\Onda.E2E.csproj --filter AndroidRoom_SupportsChatMicBackgroundAndRotation
```

Ela valida chat, microfone, ida para background/volta e rotação. No emulador o chat é obrigatório; no físico, se a UI do WebView não expuser o campo, o teste continua com os demais itens.

O teste de carga é manual e não roda no CI por padrão. Ele cria uma sala, entra com N convidados, valida a presença e troca mensagens:

```powershell
$env:ONDA_LOAD_URL = "https://onda.dpbr.net"
$env:ONDA_LOAD_CLIENTS = "3"
dotnet test Onda.E2E\Onda.E2E.csproj -c Debug --no-build --filter LoadTest
```

Use uma URL externa real (produção ou VPS de teste) para validar NAT/WAN; os testes comuns usam loopback. Sem as variáveis, o teste é ignorado.

O workflow `Load test` executa esse cenário toda segunda às 06:10 UTC, com **2 convidados** por padrão, e também pode ser disparado manualmente. Configure `ONDA_LOAD_URL` e `ONDA_LOAD_CLIENTS` como variáveis do repositório para apontar para a VPS de teste; sem elas, usa `https://onda.dpbr.net` e 2 clientes.

O teste usa o Chrome já instalado (`Channel = "chrome"`) e cai para o Chromium padrão se necessário. Ele falha se houver erro de página ou erro no console.

A acessibilidade é verificada no mesmo projeto com `axe-core` (`Deque.AxeCore.Playwright`) na home, no modal de criação, na sala (pessoas, chat e destaque), no diálogo de saída e no gate de senha, nos temas claro e escuro. Qualquer violação encontrada pelo axe falha o teste.

O que já está coberto:

- criação de sala e entrada com ou sem senha;
- bloqueio progressivo após 5 senhas erradas e a reentrada automática que não conta como falha;
- senha lembrada entre restarts, revogada ao sair, ao ser expulso ou banido, e expirada após 30 dias;
- sala cheia, limite de mensagens por janela, token de presença e limite de presença por participante;
- expurgo de presença por inatividade e por ausência de heartbeat do cliente;
- transferência de sessão para o desktop (token de uso único, expiração e bypass da senha);
- banimento por dispositivo, com expiração, revogação da senha e remoção;
- chat e nome sobrevivendo a um restart;
- cabeçalhos de segurança (CSP aplicada), `/health`, consulta de sala e presença anônima (401).

O workflow `.github/workflows/tests.yml` roda a suíte em cada push na `main` e em pull requests.

### Contraste das cores

```powershell
node tools\contrast-check.mjs
```

O script lê os tokens direto de `wwwroot/app.css` e `wwwroot/theme.css` e confere os pares de texto/fundo nos dois temas contra o mínimo **WCAG AA (4.5:1)**. Ele sai com código de erro quando algum par fica abaixo, e também roda no CI.

### CSS da home

```powershell
npm run build:home-css
npm run check:home-css
```

`Home.razor.css` é gerado a partir dos parciais em `tools/home-css/`. O CI usa `check:home-css` para impedir que o arquivo gerado fique fora de sincronia.

## Performance (Lighthouse)

O [Lighthouse CI](https://github.com/GoogleChrome/lighthouse-ci) roda no workflow `.github/workflows/lighthouse.yml` em dois perfis, com três execuções por build:

| Métrica | Desktop | Mobile |
| --- | --- | --- |
| Performance | ≥ 0.95 | ≥ 0.85 |
| Acessibilidade | ≥ 0.98 | ≥ 0.95 |
| Boas práticas / SEO | ≥ 0.98 | ≥ 0.98 |
| First Contentful Paint | ≤ 1,8 s | ≤ 2,5 s |
| Largest Contentful Paint | ≤ 2,5 s | ≤ 2,5 s |
| Total Blocking Time | ≤ 300 ms | ≤ 600 ms |
| Cumulative Layout Shift | ≤ 0.1 | ≤ 0.1 |

Para rodar localmente, publique o app (o build de `bin/` não serve para `Production` porque os static web assets ficam no publish):

```powershell
dotnet publish Onda.csproj -c Release -o "$env:TEMP\onda-publish"
```

Em outro terminal, suba o app publicado:

```powershell
$env:ASPNETCORE_URLS = "http://127.0.0.1:5080"
$env:ASPNETCORE_ENVIRONMENT = "Production"
$env:Storage__DatabasePath = "$env:TEMP\onda-lighthouse.db"
$env:Storage__BackupIntervalHours = "0"
$env:Media__Provider = "Mesh"
$env:HttpsRedirection__Enabled = "false"
$env:App__PublicUrl = "http://127.0.0.1:5080"

Set-Location "$env:TEMP\onda-publish"
dotnet Onda.dll
```

Com o app no ar:

```powershell
npm ci
npm run lighthouse
npm run lighthouse:mobile
```

Os relatórios HTML/JSON ficam em `.lighthouseci/` e `.lighthouseci-mobile/` (ignorados no Git). No CI, as duas pastas são publicadas como artifact `lighthouse-report`.

## Arquitetura

```
Blazor Server (UI, circuitos, salas, senhas, chat, presença)
        │
        ├── RoomService: presença em memória
        │     ├── heartbeat / presença
        │     └── ChatStore (SQLite): metadados e mensagens
        │
        ├── modo Mesh ─── webrtc.js (conexão direta por participante)
        │
        └── modo SFU ─── livekit-room.js ─── LiveKit Server
                                 ├── áudio, câmera e tela
                                 └── TURN (Coturn ou embutido no LiveKit)
```

- No mesh, cada pessoa cria uma `RTCPeerConnection` com cada outra pessoa e usa três transceptores fixos (microfone, vídeo, áudio da tela).
- No SFU, o app emite um **JWT LiveKit** assinado no servidor e passa apenas o token ao navegador. O token inclui a sala e a identidade do convidado.
- O servidor escolhe o modo por `Media__Provider` (`Mesh` ou `LiveKit`). Se a configuração do LiveKit estiver incompleta, o app usa mesh. Se a conexão com o SFU falhar, o app avisa; o chat e a lista de pessoas continuam funcionando.
- A presença é mantida em memória para respostas em tempo real. Metadados de sala e mensagens vão para SQLite. Ao sair a última pessoa explicitamente, as linhas são apagadas na hora; fechar/recarregar a aba deixa uma janela de 30 s para reentrar, e o janitor apaga o restante. O banco é limpo no boot do processo.
- A capacidade efetiva do mesh é limitada a **8 pessoas**; no SFU é o valor de `MAX_PARTICIPANTS` (limitado a 100).

### Principais arquivos

| Arquivo | Responsabilidade |
|---|---|
| `Services/RoomService.cs` + `RoomService.*.cs` | Fachada e partials de salas, presença, chat, moderação, handoff e sinalização |
| `Services/RoomPasswordService.cs` | Hash, verificação, memória de senha e bloqueio progressivo por sala |
| `Services/RoomHandoffService.cs` | Tokens de uso único que transferem a sessão para o app desktop |
| `Services/RoomPresenceService.cs` | Regras de heartbeat, mídia, fala, tokens e detecção de presença fantasma |
| `Services/RoomChatService.cs` | Envio, limites, mensagens de sistema e leitura do chat |
| `Services/RoomModerationService.cs` | Bloqueios, castigo, expulsão, banimento, dono e avisos |
| `Services/RoomLifecycleService.cs` | Criação, entrada, saída, renomeação, snapshots e persistência de salas |
| `Services/RoomService.Interactions.cs` | Reações, mão levantada, qualidade, bloqueio, silenciar todos e anexos |
| `Services/Storage/AttachmentStore.cs` | Arquivos do chat no disco: escrita, leitura, cotas e limpeza |
| `AttachmentEndpoints.cs` | Upload streaming e download autenticado dos anexos |
| `Services/ChatStore.cs` | Fachada da persistência, delegando para os stores de `Services/Storage/` |
| `Services/Storage/SqliteDatabase.cs` | Arquivo, conexões, esquema, backup e checkpoint do SQLite |
| `Services/Storage/SchemaMigrations.cs` | Migrações versionadas e idempotentes registradas em `schema_migrations` |
| `Services/Storage/RoomStore.cs` | Salas, configurações, visitas, expiração e limpeza |
| `Services/Storage/ChatMessageStore.cs` | Mensagens, anexos e limite por sala |
| `Services/Storage/RoomAccessStore.cs` | Autorizações de senha por convidado |
| `Services/Storage/RoomBanStore.cs` | Banimentos por dispositivo |
| `Services/Storage/GuestIdentityRepository.cs` | Identidade persistida do convidado |
| `Models/StorageOptions.cs` | Caminho configurável do banco |
| `Services/LiveKitTokenService.cs` | JWT de entrada no LiveKit, assinado com HMAC-SHA256 |
| `Models/MediaOptions.cs` | Provider, capacidade, ICE/TURN e preferências de qualidade |
| `Components/Pages/Home.razor` | Landing page, criação e listagem de salas |
| `Components/Pages/Home.razor.css` | CSS scoped gerado a partir de `tools/home-css/` |
| `tools/home-css/` + `tools/build-home-css.mjs` | Parciais por seção da home e gerador/verificador do CSS |
| `Components/Pages/Room.razor` + `Room.razor.*.cs` | Composição da sala e partials de ciclo de vida, mídia, presença, chat, moderação e diálogos |
| `Components/Shared/Room*.razor` | Header, palco, dock, chat, pessoas, gate e diálogos da sala |
| `wwwroot/js/webrtc.js` | Fachada pública do mesh; preserva os exports usados por `Room.razor` |
| `wwwroot/js/webrtc-shared.js` | Estado mutável, áudio base, notificações e utilitários do mesh |
| `wwwroot/js/webrtc-quality.js` | Normalização e aplicação de qualidade, codec e capabilities |
| `wwwroot/js/webrtc-media.js` | Fachada da mídia local do mesh |
| `wwwroot/js/webrtc-media-core.js` | Placeholders, teardown de câmera/tela e troca de tracks |
| `wwwroot/js/webrtc-media-audio.js` | Microfone e monitor de fala |
| `wwwroot/js/webrtc-media-camera.js` | Câmera, troca de dispositivo e lanterna |
| `wwwroot/js/webrtc-media-screen.js` | Compartilhamento de tela e áudio da tela |
| `wwwroot/js/webrtc-peers.js` | Peers, sinalização, áudio remoto, volume e diagnóstico |
| `wwwroot/js/webrtc-lifecycle.js` | `initialize`/`dispose`, heartbeat e ciclo da página |
| `wwwroot/js/livekit-room.js` | Fachada pública do SFU; preserva os exports usados por `Room.razor` |
| `wwwroot/js/livekit-shared.js` | Estado mutável, preferências de áudio, notificações e utilitários |
| `wwwroot/js/livekit-audio.js` | Microfone, volume, dispositivos e fala |
| `wwwroot/js/livekit-rnnoise.js` | Carregamento do worklet/wasm e ativação do RNNoise |
| `wwwroot/js/livekit-camera.js` | Câmera e troca de dispositivo |
| `wwwroot/js/livekit-screen.js` | Compartilhamento de tela e áudio da tela |
| `wwwroot/js/livekit-peers.js` | Eventos da Room, tracks remotos, PiP, volume e sync |
| `wwwroot/js/livekit-quality.js` | Qualidade e capabilities de câmera/tela |
| `wwwroot/js/livekit-lifecycle.js` | `initialize`/`dispose`, reconexão, heartbeat e página |
| `wwwroot/js/livekit-viewer.js` | Retomada de vídeo do viewer ao voltar para a aba |
| `wwwroot/js/livekit-diagnostics.js` | Snapshot de diagnóstico para E2E e depuração |
| `wwwroot/js/site.js` | Núcleo do cliente: tema, boot, helpers, qualidade, PWA, media fit e fachada `window.onda` |
| `wwwroot/js/site-native.js` | Ponte com o plugin nativo (mic, câmera, tela, áudio e exit guard) |
| `wwwroot/js/site-presence.js` | Heartbeat, visibilidade, foco e marca de aba da sala |
| `wwwroot/js/site-pull-to-refresh.js` | Pull-to-refresh da sala no mobile |
| `wwwroot/js/site-pip.js` | Orquestração do PiP de vídeo, participante e janela do desktop |
| `wwwroot/js/site-pip-render.js` | Canvas, avatar, vídeo e moldura desenhados no PiP |
| `wwwroot/js/site-notifications.js` | Preferências, sons e notificações de chat |
| `wwwroot/js/site-attachments.js` | Seletor, progresso e upload dos arquivos do chat |
| `wwwroot/js/site-desktop-capture.js` | Captura de tela via seletor nativo do app desktop |
| `wwwroot/app.css` | Design system e responsividade |
| `wwwroot/room-*.css` | Estilos da sala divididos por frame, palco, dock/painel, responsivo, leitura e diálogos |
| `deploy/` | Compose, Caddy, Coturn, Caddyfile e eggs Pterodactyl |
| `deploy/livekit/` | LiveKit standalone em container |

O `RoomLifecycleService` é o dono do lock que protege o dicionário de salas e o `RoomState` compartilhado. O `RoomService` usa o mesmo lock nas fachadas de presença, chat e moderação; nenhum serviço deve acessar o estado das salas sem ele.

O `ChatStore` continua sendo o ponto único de injeção para persistência. Internamente ele apenas delega: `SqliteDatabase` cuida do arquivo/esquema/backup, e `RoomStore`, `ChatMessageStore`, `RoomAccessStore`, `RoomBanStore` e `GuestIdentityRepository` cuidam de uma tabela ou grupo coeso de tabelas. Nenhum serviço de sala fala SQL diretamente.

O esquema usa migrações versionadas em `SchemaMigrations`: bancos antigos recebem a versão 1 de forma idempotente e migrações futuras rodam uma única vez dentro de uma transação. O CSS da home é gerado por `npm run build:home-css`; edite `tools/home-css/*.css`, nunca o `Home.razor.css` diretamente.

O cliente também é dividido: os módulos `site-*.js` registram funções em `window.OndaModules`, carregam antes do núcleo e o `site.js` publica a API congelada em `window.onda`. A ordem dos `<script>` no `App.razor` importa: `site-native.js` vem antes de presença/pull-to-refresh/notificações, `site-pip-render.js` vem antes de `site-pip.js`, e `site.js` fica por último. O teste E2E `ClientAssetsTests` confere que todos os métodos usados pelo Blazor continuam expostos.

No mesh, `webrtc.js` é apenas a fachada que reexporta `webrtc-lifecycle.js`, `webrtc-media.js`, `webrtc-quality.js` e `webrtc-peers.js`; eles compartilham o estado mutável de `webrtc-shared.js`. O E2E de sala importa a versão fingerprinted do módulo e valida `initialize`, `getDiagnostics`, peers, qualidade e o contrato de exports.

O mesmo padrão vale para o SFU: `livekit-room.js` reexporta ciclo de vida, áudio, câmera, tela, peers, qualidade e diagnóstico, todos sobre `livekit-shared.js`. O E2E com LiveKit local importa a versão fingerprinted, confirma `roomState: connected`, publica microfone/câmera com dispositivo falso e valida o segundo participante e o chat.

## Deploy com Docker

Consulte o guia completo em **[`deploy/README.md`](deploy/README.md)**.

Resumo:

```bash
cd Onda/deploy
cp .env.example .env
# edite domínios, chaves do LiveKit e credenciais do TURN
docker compose -f docker-compose.yml -f docker-compose.tls.yml up -d --build
```

Serviços incluídos:

- **Onda** (Blazor Server);
- **LiveKit** (`livekit/livekit-server`);
- **Coturn** (TURN);
- **Caddy** opcional para HTTPS/WSS.

O app grava o banco em `/data/onda.db`, no volume `onda_data`. O volume não guarda histórico de salas encerradas: as linhas são apagadas quando a sala esvazia.

Para rodar o LiveKit em um container separado do app, use [`deploy/livekit/docker-compose.yml`](deploy/livekit/docker-compose.yml) com o overlay de TLS. Depois aponte o app para o `wss://` gerado.

O Compose expõe somente as portas necessárias e separa as faixas UDP do SFU (`50000-50040`) das do TURN (`49160-49200`). Sem o Caddy, use seu próprio proxy reverso com TLS.

## Pterodactyl

Há dois eggs em [`deploy/pterodactyl/`](deploy/pterodactyl/):

- **app** — usa o runtime .NET 10 do Pterodactyl e compila o projeto a cada boot; com `AUTO_UPDATE=1`, busca o último commit do branch antes de compilar;
- **LiveKit SFU** — baixa o binário oficial e expõe sinalização + RTC/TCP + RTC/UDP em alocações separadas.

O app aponta para o LiveKit externo pelas variáveis `LIVEKIT_URL`, `LIVEKIT_API_KEY` e `LIVEKIT_API_SECRET`. O TURN continua separado; a stack Docker principal inclui Coturn. O README do egg explica as alocações, o proxy `wss://` e o banco SQLite.

## Limites e notas de produção

- **Persistência**: salas ativas e chat ficam em SQLite; a presença fica em memória. Reiniciar o app limpa o banco porque os circuits de navegador foram perdidos. Ao sair a última pessoa explicitamente, o histórico é apagado imediatamente; fechar/recarregar a aba tem uma janela de 30 s para reentrar, e o janitor apaga depois. Participantes fantasmas são removidos em até 2 minutos.
- **Sem contas**: acesso por link + senha opcional; nomes livres.
- **Sem gravação**: áudio e vídeo não são gravados.
- **SFU de nó único** no pacote Docker. Para múltiplos nós LiveKit, adicione Redis e balanceamento (o Compose foi deixado deliberadamente simples).
- **TURN**: o Compose usa Coturn com credenciais estáticas. Para produção maior, rotacione credenciais ou use credenciais TURN temporárias.
- **NAT/portas**: em uma VPS, libere os ranges UDP no firewall. LiveKit precisa anunciar o IP público; o Compose ativa `use_external_ip`. Se a descoberta falhar, use o fallback de IP nos arquivos de configuração.
- **Produção validada em `https://onda.dpbr.net`**: Nginx com HTTPS, `/health` 200, CSP/HSTS, download e página 404. O navegador criou uma sala e abriu o WebSocket do LiveKit (`wss://livekit.dpbr.net`, HTTP 101) sem erros no console.
- **Docker validado localmente** (Docker Desktop/Windows): build da imagem, `/health`, healthcheck, backup no volume, restore do SQLite e a stack `onda` + LiveKit + TURN. Caddy é opcional; a produção usa Pterodactyl + Nginx.
- **Codec**: o navegador/SFU pode fazer fallback. A preferência é uma dica, não uma garantia de codec.

### Chamadas no celular e em segundo plano

- O PWA instalado **não ganha execução contínua**: Android e, principalmente, iOS suspendem abas/web apps em segundo plano. Service workers não mantêm WebRTC nem WebSocket ativos.
- Enquanto a pessoa está na sala, o app usa a **Screen Wake Lock API** para evitar o desligamento automático da tela. Isso reduz muito a interrupção por inatividade, mas não impede o usuário de bloquear o aparelho manualmente.
- Se o sistema suspender a página por mais de dois minutos, a presença expira; depois de mais 30 segundos sem ninguém, a sala é apagada.
- Para manter microfone/chamada ativos com a tela bloqueada ou o app realmente em segundo plano, é necessário um **app nativo** com serviço de primeiro plano no Android e modo de áudio em segundo plano no iOS. Isso não é possível de garantir em PWA.

## Terceiros

O cliente **LiveKit JavaScript 2.15.6** é distribuído em `wwwroot/js/vendor/` sob Apache 2.0; o texto da licença está em `wwwroot/js/vendor/livekit-client.LICENSE`. O restante da interface (CSS, ícones SVG e componentes) é próprio do projeto.

## Licença

MIT. Veja [`LICENSE`](LICENSE).

O copyright está como `Raian Collyn`. Se o titular legal for uma empresa, troque
o nome no arquivo `LICENSE` antes de distribuir.


## Verificações realizadas

- Build limpo em `net10.0`.
- Dois contextos Chromium no modo **mesh**: áudio bidirecional, câmera, entrada tardia, chat, presença, volumes, senha e compartilhamento de tela.
- Modo **SFU com LiveKit local**: conexão, publicação de microfone, câmera, tela com áudio, chat, mute, volume individual e entrada tardia; testado com 3 participantes simultâneos.
- **SQLite**: mensagem enviada antes da entrada do segundo participante apareceu no histórico do segundo; badge de não lidas; reload do único participante manteve sala e histórico; exclusão imediata no Sair explícito; exclusão após a janela de 30 s quando a aba foi fechada; link encerrado caiu no fallback; banco limpo no restart.
- Preferências de qualidade: 720p/60 fps/4 Mbps com VP9 preferido no mesh, atualização para 1080p/30 fps/5 Mbps durante o compartilhamento, e 720p/60 fps no SFU com camada de vídeo remota em resolução máxima.
- Layout mobile sem overflow horizontal em 320px e 390px; barra de ações do diálogo de qualidade fixa e acessível no celular.
- **Tela cheia e overlays**: fullscreen da sala e de uma mídia individual no Chromium; overlays visíveis ao entrar, ocultos após 3 s parado ou ao sair com o mouse, e reexibidos ao mover o mouse; layout mobile 390px sem overflow.
- **Qualidade ao vivo e controles de tela**: no modo SFU, salvar qualidade durante a transmissão manteve a mesma faixa de captura, o mesmo track remoto e a publicação ativa; áudio da tela foi silenciado/reativado; troca de tela gerou nova captura mantendo a transmissão e o estado de mudo. Os mesmos fluxos foram validados no modo mesh, incluindo o botão dedicado de parar.
- **Firefox**: detectado por user-agent; aviso no modal de qualidade e toast ao iniciar compartilhamento sem faixa de áudio; botão de áudio da tela fica desabilitado. Testado com user-agent do Firefox em Chromium.
- **Temas**: preferência do sistema aplicada no primeiro acesso (claro/escuro), menu **Claro/Escuro/Sistema**, persistência em `localStorage` após reload e navegação, retorno ao modo Sistema removendo a preferência, mudança ao vivo quando o sistema muda e a preferência é Sistema, e layout sem overflow em 320 px e 390 px. Home clara/escura, sala clara/escura, gate claro, fallback, páginas de erro e modais de criação/qualidade verificados visualmente.
- **Home atualizada**: narrativa de tela/chat, controles ao vivo, qualidade durante a transmissão, privacidade sem gravação e cópia revisada; cards flutuantes do preview ocultos no mobile.
- **Auto-update do egg**: `AUTO_UPDATE=1` faz `git fetch` e recompila no boot; pull com `reset --hard`, build atômico e fallback para a versão anterior se a compilação falhar. Validado com ShellCheck e JSON; agendamento periódico fica a cargo de um restart no Pterodactyl.
- Build e `dotnet publish` em Release; inicialização por `--contentRoot` validada para o fluxo do Pterodactyl.
- `docker-compose*.yml` validado como YAML, `egg-onda.json` e `egg-livekit.json` validados como JSON; imagens `dotnet/sdk:10.0.403`, `dotnet/aspnet:10.0.14`, `livekit/livekit-server:v1.13.11` e os yolks `dotnet_10`/`debian` verificadas.
