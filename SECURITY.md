# Política de segurança

## Como reportar

Não abra uma issue pública para vulnerabilidades. Envie um e-mail para
**seguranca@dpbr.net** com:

- descrição do problema e impacto;
- passos para reproduzir;
- versão/commit e navegador ou app usado;
- se possível, uma prova de conceito.

Você receberá uma confirmação em até 3 dias úteis. Trabalhamos em uma correção
e combinamos a divulgação depois que ela estiver disponível.

## Escopo

- `onda.dpbr.net` e endpoints `/api/*`;
- aplicativos Onda Desktop (Windows) e Onda Mobile (Android);
- fluxo de handoff, presença, chat e anexos.

## Fora de escopo

- engenharia social;
- ataques de negação de serviço volumétricos;
- relatos gerados apenas por scanners sem impacto demonstrado.

## Boas práticas do projeto

- Segredos nunca entram no repositório; use `deploy/.env`.
- O CI roda `gitleaks` em todo push e pull request.
- Dependências são atualizadas pelo Dependabot.
- O app não aceita upload acima de 1 GB por arquivo e limita o espaço por sala.
