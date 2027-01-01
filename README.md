# Alizep

[![Foundation checks](https://github.com/NdoleStudio/alizep/actions/workflows/foundation.yml/badge.svg)](https://github.com/NdoleStudio/alizep/actions/workflows/foundation.yml)

Alizep is a multi-currency financial management application. This repository
starts with the Phase 1 foundation: organisations, Clerk authentication
and roles, integration API keys, and a generated API client. The backend now
includes the ledger's account chart, versioned exchange-rate schedule, forward
journal posting, bounded historical corrections, account statements, wallet
valuations and daily movement reports with optional background publication.
Large corrections, historical inserts and rate previews can be queued
separately when the background executor is enabled. A rate preview requires
explicit confirmation by the initiating Admin before publication.

| Component                      | Purpose                                                                        |
| ------------------------------ | ------------------------------------------------------------------------------ |
| [api/Api](api/README.md)       | .NET 10 API, PostgreSQL schema and explicit EF Core migrations                 |
| [api/Api.Tests](api/Api.Tests) | API and PostgreSQL integration tests using Testcontainers                      |
| [web](web/README.md)           | Static Next.js export, Material UI and browser-side Clerk React authentication |
| [scripts](scripts)             | Reproducible build, contract and browser checks                                |

**Continuing development?** Start with the [engineering handoff](docs/architecture.md)
for the current architecture, remaining work and Copilot session startup.
The [algorithm reference](docs/algorithms.md) walks through posting, FX,
corrections, job recovery and reporting with examples and regression tests.

## Development

Use the pinned .NET SDK in `global.json`, Node version in `.node-version` and
pnpm version in `web/package.json`. Open `api\Api.slnx` for both backend projects.
The [API guide](api/README.md) covers
PostgreSQL, migrations and server-side Clerk settings. The
[web guide](web/README.md) covers public build settings, local development and
the separate live Clerk checks. Start with the `.env.example` files and keep
local credentials out of Git.

For frontend work, see the [Alizep logo usage guide](web/README.md#alizep-logos)
and the [original SVG assets](assets).

For offline verification, run these commands from the repository root with
PowerShell 7 and Docker running:

```powershell
$env:NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY = 'pk_test_' + [Convert]::ToBase64String(
  [Text.Encoding]::UTF8.GetBytes('clerk.alizep.test$'))
$env:NEXT_PUBLIC_API_URL = 'https://api.alizep.test'
pwsh -NoProfile -File scripts\verify-foundation.ps1
```

These synthetic public settings cannot authenticate. The GitHub Actions
workflow checks the foundation without deploying it. The frontend targets
Cloudflare Pages without Workers; the API runs separately.

The [cutover runbook](docs/cutover.md) separates offline checks, approved
rehearsals, deployment and the decision to enable financial writes.

See the [approved architecture](docs/superpowers/specs/2026-10-07-alizep-rewrite-design.md)
for the accounting requirements and delivery phases. The previous applications
and their history remain in [alizep-legacy](https://github.com/NdoleStudio/alizep-legacy).

## License

Alizep is licensed under the [GNU Affero General Public License, version 3 only](LICENSE)
(`AGPL-3.0-only`). Third-party components and assets retain their respective licenses.
