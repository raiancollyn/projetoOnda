# Contribuindo

Obrigado por ajudar o Onda. O fluxo é simples:

1. Abra uma issue descrevendo o problema ou a ideia.
2. Crie um branch curto (`fix/chat-scroll`, `feat/reacoes`).
3. Faça a mudança com testes.
4. Rode a suíte local.
5. Abra o pull request usando o template.

## Requisitos

- .NET SDK 10;
- Node.js 22 para os scripts de CSS e Lighthouse;
- para E2E: `dotnet tool restore` e `npx playwright install chromium`.

## Antes de abrir o PR

```powershell
dotnet test Onda.Tests\Onda.Tests.csproj
dotnet build Onda.csproj
dotnet test Onda.E2E\Onda.E2E.csproj
npm run check:home-css
```

Testes que dependem de ambiente (LiveKit, desktop, Android, carga) ficam
gated por variáveis e são ignorados no CI Linux. O README explica cada um.

## Proteção do branch `main`

A proteção é uma configuração do GitHub, não um arquivo do repositório. Em
**Settings → Branches → Branch protection rules**, exija pull request, revisão
e os checks `Testes`, `Cross-browser` e `Security` antes do merge. Rode também
`Load test` e `Lighthouse` manualmente quando a mudança afetar mídia ou
performance.

## Estilo

- Código e comentários em português ou inglês, seguindo o arquivo ao redor.
- Sem `Console.WriteLine`; use `ILogger`.
- Serviços novos entram no `Program.cs` e ganham teste unitário.
- Migrações SQLite são versionadas em `Services/Storage/SchemaMigrations.cs`.
- Textos de UI em pt-BR, com `aria-label` quando o ícone não tem texto.
