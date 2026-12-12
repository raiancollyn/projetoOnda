# Política de privacidade

O Onda é um serviço de salas de conversa. Esta política descreve quais dados o
serviço guarda e por quanto tempo.

## Dados tratados

| Dado | Finalidade | Retenção |
| --- | --- | --- |
| Cookie `onda_guest` (token opaco) | Manter nome, avatar e autoria da sala entre recarregamentos | 90 dias, renovado a cada uso |
| Nome de exibição e tom do avatar | Identificar você na sala | Junto com a identidade |
| Metadados da sala (nome, dono, senha com hash) | Permitir entrada e administração | Até 30 minutos depois de a sala ficar vazia |
| Mensagens de chat e arquivos enviados | Entregar o histórico da sala | Junto com a sala; arquivos apagados no mesmo momento |
| Visitas (entrada/saída) | Presença e moderação | Junto com a sala |
| Banimentos | Impedir reentrada de quem foi banido | Até expirar ou a sala ser apagada |
| Endereço IP | Limites antiabuso e segurança | Não é persistido em banco pelo app |

O endereço IP pode aparecer nos logs do proxy e do provedor de hospedagem por
um período curto, para operação e segurança.

## Áudio, vídeo e tela

As mídias passam pelo servidor de mídia (LiveKit) ou diretamente entre os
navegadores (modo P2P). O Onda não grava chamadas por padrão. Se a gravação for
habilitada no futuro, ela exigirá consentimento explícito na sala.

## Compartilhamento

Não vendemos dados. Não usamos rastreadores de publicidade. O serviço usa
apenas os provedores necessários para hospedagem, mídia e entrega do site.

## Seus direitos (LGPD)

Você pode solicitar acesso, correção ou exclusão dos seus dados pelo e-mail
**privacidade@dpbr.net**. Como o modo é anônimo, informe o código da sala e o
nome usado para localizarmos o registro.

## Segurança

Senhas de sala são guardadas com PBKDF2 e salt. Cookies são `HttpOnly`,
`SameSite=Lax` e `Secure` quando a conexão é HTTPS. Arquivos enviados ficam
fora do banco, em uma pasta por sala, apagada junto com ela.

## Contato

- Privacidade: privacidade@dpbr.net
- Segurança: seguranca@dpbr.net
