# Onda no Pterodactyl

O pacote tem **dois eggs independentes**:

| Egg | Papel |
|---|---|
| [`egg-onda.json`](egg-onda.json) | App Blazor, presença, salas, chat e emissão de tokens |
| [`egg-livekit.json`](egg-livekit.json) | LiveKit SFU dedicado, com o app apontando para ele |

O TURN continua separado. O app aceita um TURN externo pelas variáveis `TURN_URL`, `TURN_USERNAME` e `TURN_PASSWORD`; a stack Docker principal inclui Coturn, mas o egg do LiveKit não o embute.

## Por que separar?

O Pterodactyl é excelente para processos com portas bem definidas. WebRTC precisa de:

- uma porta de sinalização WebSocket;
- uma porta TCP para mídia;
- uma porta UDP para mídia;
- TLS na sinalização para o navegador aceitar `wss://`;
- um IP público que os participantes alcancem.

Colocar o app, o LiveKit e o TURN no mesmo container obrigaria a expor ranges UDP e complicaria o ciclo de vida de cada processo. Separar permite reiniciar o app sem derrubar chamadas e escalar o LiveKit de forma independente.

O caminho mais completo continua sendo a VPS com Docker Compose: ela entrega app + LiveKit + Coturn + Caddy. Os eggs são a alternativa para quem quer cada serviço em um servidor do painel.

## Egg do app

### Instalação

1. Publique este repositório em um Git acessível pelo nó.
2. Importe `egg-onda.json`.
3. Crie o servidor usando a imagem **Dotnet 10 Pterodactyl yolk**.
4. Preencha:
   - `GIT_ADDRESS` e `BRANCH`;
   - `PROJECT_DIR` — use `.` quando o repositório for a própria pasta do projeto (como em `raiancollyn/projetoOnda`); use `Onda` se o `.csproj` estiver em uma subpasta;
   - `AUTO_UPDATE` — `1` para buscar o último commit do `BRANCH` a cada inicialização (padrão `0`);
   - `APP_PUBLIC_URL` — URL HTTPS do app, usada nos links de convite;
   - `DATABASE_PATH` — padrão `/home/container/data/onda.db`;
   - `MAX_PARTICIPANTS`;
   - `LIVEKIT_URL`, `LIVEKIT_API_KEY` e `LIVEKIT_API_SECRET` — os mesmos do egg LiveKit;
   - opcionalmente `TURN_URL`, `TURN_USERNAME` e `TURN_PASSWORD`.
5. Configure um proxy reverso HTTPS para a porta alocada. O app escuta HTTP; câmera, microfone e tela exigem HTTPS fora de `localhost`.

### Página de manutenção durante o restart

Durante um deploy o Wings encerra o processo e a alocação deixa de aceitar
conexões. O Nginx responde **502** antes de o app existir novamente. A página de
manutenção não pode vir do container do app, porque ele está desligado; ela deve
ficar no **host do Nginx**, fora do ciclo de vida do Pterodactyl.

Copie a página para o host:

```bash
sudo mkdir -p /var/www/onda
sudo cp deploy/nginx/maintenance.html /var/www/onda/maintenance.html
```

No server block que aponta para a alocação:

```nginx
map $http_upgrade $onda_connection_upgrade {
    default upgrade;
    ''      close;
}

error_page 502 503 504 /maintenance.html;

location = /maintenance.html {
    root /var/www/onda;
    internal;
    add_header Cache-Control "no-store, no-cache, must-revalidate";
}

location / {
    # IP:PORTA da allocation primária do servidor no Pterodactyl.
    proxy_pass http://IP_DO_NO:PORTA_DA_ALOCACAO;

    proxy_intercept_errors on;
    proxy_connect_timeout 5s;
    proxy_read_timeout 3600s;
    proxy_send_timeout 3600s;
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection $onda_connection_upgrade;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-Proto $scheme;
    # Sem X-Forwarded-For o app vê todos os clientes como o IP do Nginx,
    # o que quebra o rate limit por IP e os logs de origem.
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-Host $host;
}
```

A alocação aparece no painel do servidor. Se o Nginx estiver no **mesmo nó** e a
alocação estiver publicada em todas as interfaces, normalmente pode usar
`127.0.0.1:PORTA_DA_ALOCACAO`. Confirme com:

```bash
ss -ltnp | grep PORTA_DA_ALOCACAO
```

Se o Nginx estiver em outro host, use o IP do nó ou da máquina que hospeda o
Wings. Não use o IP interno do container: ele muda a cada recriação.

A página continua disponível mesmo quando o container do app está parado. O
botão **Tentar novamente** recarrega a mesma URL depois que o deploy termina.

Se o Nginx também estiver rodando em outro servidor do Pterodactyl, coloque
`maintenance.html` no volume desse servidor de Nginx e ajuste o `root` para o
caminho correspondente. O importante é que o arquivo esteja no mesmo container
do Nginx, nunca no container do app.

> Se houver Cloudflare na frente, use `error_page 502 503 504 =200 /maintenance.html;`
> para o Cloudflare repassar o HTML em vez de mostrar a página de erro dele.
> Nesse caso o status HTTP será 200 e os monitores externos não verão o 502.

O install clona o repositório para `/home/container/source`. No boot, `start.sh` publica o projeto em `/home/container/app` e executa o app. O primeiro boot precisa de internet para restaurar o NuGet; os seguintes usam o cache.

### Atualizações automáticas

Com `AUTO_UPDATE=1`, o `start.sh` faz `git fetch` do `BRANCH` antes de compilar:

- se o commit remoto for diferente do local, aplica `git reset --hard` e recompila;
- se falhar a consulta ao Git, inicia com o código atual;
- a compilação é feita em um diretório temporário; se falhar, a versão anterior em `/home/container/app` continua sendo usada;
- a checagem acontece **na inicialização**, não durante uma chamada. Para verificar periodicamente, crie um **Schedule** no Pterodactyl com a ação **Restart** no horário desejado (por exemplo, de madrugada).

O pull descarta alterações locais em `/home/container/source` e executa o código do branch. Proteja o branch (2FA, revisão e branch protection) porque um commit novo passa a rodar no servidor após o próximo restart.

> Em servidores já criados, a variável `AUTO_UPDATE` pode não aparecer só por atualizar o egg. Se ela não estiver disponível no painel, recrie o servidor com o egg atualizado ou adicione a variável pelo fluxo do painel. O install precisa ser refeito para copiar o novo `start.sh`.

### Banco SQLite

O app grava metadados e chat em `DATABASE_PATH` enquanto a sala tem usuários. Ao clicar em **Sair**, a sala e **todo o histórico** são apagados do SQLite imediatamente. Fechar ou recarregar a aba deixa uma janela de 30 segundos para reentrar; depois o janitor remove a sala vazia e o histórico. O arquivo fica no volume do servidor, fora de `/home/container/app`.

O banco é limpo também quando o processo inicia: depois de um restart, as antigas sessões de navegador não existem mais, então não há usuários reais nas salas.

### Backup offsite no Google Drive

O app grava uma cópia local do SQLite a cada 24 h em `data/backups` (retenção padrão: 7). Para tirar essas cópias da VPS, use `rclone` com um remote do Google Drive.

Na VPS, como root:

```bash
curl https://rclone.org/install.sh | sudo bash
sudo rclone config
```

Crie um remote chamado `gdrive`, escolha o storage `drive`, deixe `client_id`/`client_secret` vazios e use o escopo de acesso total. Em uma VPS sem navegador, responda `n` para auto config, abra a URL exibida no seu computador, autorize e cole o código de volta no terminal.

Teste e crie a pasta:

```bash
sudo rclone lsd gdrive:
sudo rclone mkdir gdrive:onda-backups
```

Instale o script e o timer:

```bash
sudo install -m 755 deploy/backup-offsite.sh /usr/local/bin/onda-backup-offsite.sh
sudo install -m 644 deploy/systemd/onda-backup.service /etc/systemd/system/
sudo install -m 644 deploy/systemd/onda-backup.timer /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now onda-backup.timer
```

Teste uma sincronização manual:

```bash
sudo ONDA_BACKUP_DIR=/var/lib/pterodactyl/volumes/<uuid>/data/backups \
  ONDA_BACKUP_REMOTE=gdrive:onda-backups \
  /usr/local/bin/onda-backup-offsite.sh
```

O script autodetecta a pasta se `ONDA_BACKUP_DIR` não for informado. Ele faz `rclone sync`, então o destino espelha as cópias locais atuais.

Para conferir:

```bash
sudo rclone ls gdrive:onda-backups
sudo systemctl list-timers onda-backup.timer
sudo journalctl -u onda-backup.service -n 50
```

Para restaurar, baixe uma cópia e siga o procedimento normal: pare o servidor no painel, remova `onda.db-wal`/`onda.db-shm`, copie o arquivo para `data/onda.db` e inicie de novo.

O backup contém metadados, chat e hashes de senha. Se quiser criptografar antes de enviar, crie um remote `crypt` sobre o `gdrive` e use, por exemplo, `ONDA_BACKUP_REMOTE=gdrive-crypt:onda-backups`.

## Egg do LiveKit

### Alocações

O egg precisa de **três portas**:

| Variável | Uso |
|---|---|
| `SERVER_PORT` (primária, automática) | sinalização WebSocket |
| `RTC_TCP_PORT` | mídia WebRTC via TCP |
| `RTC_UDP_PORT` | mídia WebRTC via UDP |

Crie as alocações no painel e informe os mesmos números em `RTC_TCP_PORT`/`RTC_UDP_PORT`. O Wings publica cada allocation em TCP **e** UDP, então o mesmo número cobre os dois protocolos. O egg usa um único port UDP (o Pterodactyl não aloca ranges de forma prática). Para muitas salas simultâneas, prefira a VPS com Compose.

Se a descoberta automática do IP público via STUN falhar, preencha a variável `NODE_IP` com o IP público do nó (ou defina `LIVEKIT_RTC_USE_EXTERNAL_IP=false` para rede local).

### Desligamento e restart

O LiveKit faz um desligamento gracioso: ao receber o primeiro `SIGINT`, ele para de aceitar novas conexões e espera os participantes saírem. Isso pode deixar o restart parado em:

```text
waiting for participants to exit
```

O egg usa um wrapper (`livekit-start.sh`) que encaminha o primeiro sinal e, depois de `SHUTDOWN_GRACE_SECONDS`, envia um segundo `SIGINT`. O segundo sinal aciona o modo forçado do LiveKit e encerra o processo mesmo com participantes conectados.

O padrão é **10 segundos**. Use `0` para forçar imediatamente ou aumente se quiser dar mais tempo para os clientes saírem.

### Opções de inicialização

As variáveis abaixo são lidas pelo LiveKit ou pelo wrapper:

| Variável | Padrão | Efeito |
|---|---|---|
| `LIVEKIT_KEYS` | `devkey: ...` | par API key/secret |
| `RTC_TCP_PORT` | `7881` | mídia WebRTC via TCP |
| `RTC_UDP_PORT` | `7882` | mídia WebRTC via UDP |
| `LIVEKIT_RTC_USE_EXTERNAL_IP` | `true` | anuncia o IP público descoberto via STUN |
| `NODE_IP` | vazio | IP anunciado; útil em NAT ou múltiplas interfaces |
| `LIVEKIT_LOGGING_LEVEL` | `info` | `debug`, `info`, `warn` ou `error` |
| `LIVEKIT_ROOM_EMPTY_TIMEOUT` | `300` | segundos que uma sala vazia permanece aberta |
| `LIVEKIT_ROOM_DEPARTURE_TIMEOUT` | `20` | segundos após o último participante sair |
| `LIVEKIT_RTC_FORCE_TCP` | `false` | força mídia por TCP quando UDP está bloqueado |
| `SHUTDOWN_GRACE_SECONDS` | `10` | carência antes do segundo `SIGINT` |
| `LIVEKIT_EXTRA_ARGS` | vazio | argumentos adicionais para o `livekit-server` |

Exemplos de `LIVEKIT_EXTRA_ARGS`:

```text
--room.max_participants=50 --logging.pion_level=warn
```

As flags são separadas por espaço. Não coloque as portas nesse campo; use `RTC_TCP_PORT`/`RTC_UDP_PORT`. Para qualquer outra opção, consulte `livekit-server help-verbose`.

### Instalação

1. Importe `egg-livekit.json`.
2. Crie o servidor e adicione as alocações.
3. Em `LIVEKIT_KEYS`, informe `apiKey: apiSecret` (o secret precisa de 32+ caracteres).
4. Aponte o domínio `wss://livekit.seudominio.com` para a porta primária por um proxy reverso com TLS.
5. No egg do app, use a mesma API key/secret em `LIVEKIT_URL` (`wss://...`), `LIVEKIT_API_KEY` e `LIVEKIT_API_SECRET`.

O install baixa o binário oficial `livekit-server` 1.13.11, cria o wrapper `livekit-start.sh` e configura o startup para usá-lo. O processo não usa banco nem Redis: é um nó único.

> Ao atualizar um servidor LiveKit que já existe, rode **Reinstall Server** no painel depois de importar o egg novo. O reinstall recria o `livekit-start.sh`; sem ele, o startup `/bin/bash /home/container/livekit-start.sh` falha.

Exemplo de proxy (Caddy) na máquina do nó:

```caddyfile
livekit.seudominio.com {
    reverse_proxy 127.0.0.1:PORTA_DA_ALOCACAO_PRIMARIA
}
```

Abra a porta primária apenas para o proxy, e as portas `RTC_TCP_PORT`/`RTC_UDP_PORT` diretamente para os navegadores.

## ARM64 (Oracle Ampere)

Não é necessário um egg separado para ARM64:

- o runtime do app (`yolks:dotnet_10`) e o instalador têm imagens `linux/arm64`;
- o egg do LiveKit detecta `aarch64|arm64` e baixa o binário `linux_arm64` correto;
- o SQLite do app publica `libe_sqlite3` para `linux-arm64`;
- as imagens Docker do Compose (`livekit`, `coturn`, `caddy`, .NET) também são multi-arquitetura.

O log `livekit_1.13.11_linux_arm64.tar.gz` mostra que a detecção funcionou. Se o download falhar, o problema é DNS/rede de saída do node, não a arquitetura.

> O egg do app compila no primeiro boot e precisa de acesso ao NuGet. Corrigir apenas o LiveKit por upload manual não resolve um DNS quebrado para o app; o node precisa de rede de saída ou de uma imagem do app já publicada.

## Panic `invalid argument to Intn` ao iniciar o LiveKit

Era causado por passar o **mesmo valor** para `--rtc.port_range_start` e `--rtc.port_range_end` com `use_external_ip=true`. O LiveKit tenta sortear uma porta dentro de um range de tamanho zero e entra em panic.

O egg agora usa `--udp-port` com uma única porta. O comando fica dentro do wrapper:

```bash
/home/container/livekit-server \
  --bind 0.0.0.0 \
  --port "$SERVER_PORT" \
  --rtc.tcp_port "$RTC_TCP_PORT" \
  --udp-port "$RTC_UDP_PORT"
```

Se o servidor já foi criado com o startup antigo, edite o **Startup Command** do servidor no Pterodactyl e use:

```text
/bin/bash /home/container/livekit-start.sh
```

Não use `${SERVER_PORT}` diretamente no campo **Startup Command**. O Pterodactyl substitui apenas a sintaxe `{{SERVER_PORT}}`; `${...}` fica literal e o LiveKit recebe uma porta inválida.

## Fica em “ligando” e não inicia

Confira o **Startup Command** do servidor no painel. Se estiver assim, está errado:

```text
/home/container/livekit-server ... --port ${SERVER_PORT}
```

O terminal mostra os `${...}` literalmente e o processo não chega a registrar o início.

Use:

```text
/bin/bash /home/container/livekit-start.sh
```

Se o arquivo não existir:

1. importe o egg atualizado;
2. rode **Reinstall Server**;
3. edite o **Startup Command** para o comando acima;
4. inicie novamente.

O egg também aceita o comando direto abaixo, mas ele não tem a proteção de desligamento do wrapper:

```text
/home/container/livekit-server --bind 0.0.0.0 --port {{SERVER_PORT}} --rtc.tcp_port {{RTC_TCP_PORT}} --udp-port {{RTC_UDP_PORT}}
```

## Se o import retornar 500

O importador do Pterodactyl valida o campo `author` do egg como **e-mail**. Um valor como `onda` faz a validação falhar no `save()` do model e o painel pode responder com 500 em vez de mostrar o erro. Os eggs deste repositório usam `onda@example.com`.

Também removemos o campo virtual `field_type` das variáveis, que não é uma coluna do banco e pode quebrar painéis mais antigos.

Ao salvar um egg já importado, o formulário valida `label|imagem` e **não aceita parênteses no label**. Os rótulos agora são `Dotnet 10 Pterodactyl yolk` e `Debian Pterodactyl yolk`. Se você já importou a versão anterior, remova os parênteses no campo de imagens e salve novamente.

Se ainda falhar:

1. confirme que está enviando o `.json` novo, não uma cópia antiga;
2. veja `storage/logs/laravel.log` no painel (procure `DataValidationException`, `SQLSTATE` ou `JsonException`);
3. confira `upload_max_filesize`/`post_max_size` do PHP (os eggs têm poucos KB, mas o limite pode estar baixo);
4. teste primeiro o `egg-livekit.json`, que tem menos variáveis, para isolar o problema.

## Limitações

- O TURN não está embutido no egg do LiveKit. Use um Coturn externo ou a stack Docker completa.
- Um único port UDP no Pterodactyl é suficiente para uso pequeno/médio, mas não tem a flexibilidade de um range dedicado.
- O proxy TLS da sinalização não é criado pelo egg; você precisa configurá-lo.
- O app compila o projeto a cada boot; pode demorar alguns segundos. Com `AUTO_UPDATE=1` há também a consulta ao Git antes da compilação.
- `AUTO_UPDATE` verifica apenas na inicialização; atualizações em tempo real exigiriam reiniciar o processo e derrubar os circuitos Blazor ativos.
- O banco SQLite é um arquivo local. Não compartilhe o mesmo arquivo entre dois servidores do app.
- Este repositório não foi importado em uma instalação Pterodactyl real neste ambiente; os eggs foram validados como JSON e os scripts seguem o formato/entrypoint dos yolks oficiais.
