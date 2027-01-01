# Alizep static frontend

This foundation uses the Next.js App Router with `output: "export"`. `build`
produces `out` for static hosting (Cloudflare Pages); it does not require a
Next.js server or Workers. The public root offers Clerk modal sign-in.
`/dashboard/`, `/accounts/`, `/rates/`, `/transactions/`, `/reports/`,
`/onboarding/`, and `/settings/` are static entry points whose
organisation content is loaded in the browser. No financial data is invented.
Building needs public configuration, but no live credentials or Clerk backend
secret; an offline synthetic publishable key is suitable only for build checks.

## Docker demo

Build the static export with your development publishable key and local API
URL in `web\.env.local`. From the repository root:

```powershell
corepack pnpm@12.10.1 --dir web run build
docker build -t alizep-web:demo web
docker run -d --name alizep-demo-web -p 127.0.0.1:3000:80 alizep-web:demo
```

Open `http://localhost:3000`. The API must separately allow this exact origin.
The image serves the export only. Directory redirects are relative so Clerk
callbacks keep the mapped port and query string. Rebuild after changing public
settings. Do not put API secrets in the export.

## Toolchain and checks

Use Node **24.21.0** (`.node-version`) and **pnpm 12.10.1**. From the repository
root in PowerShell:

```powershell
# Offline checks only: these public synthetic values cannot authenticate.
$env:NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY = 'pk_test_' + [Convert]::ToBase64String(
  [Text.Encoding]::UTF8.GetBytes('clerk.alizep.test$'))
$env:NEXT_PUBLIC_API_URL = 'https://api.alizep.test'
pwsh -NoProfile -File scripts\verify-foundation.ps1
```

Prerequisites: PowerShell 7+, Git, .NET SDK **10.0.401**, Node **24.21.0**,
pnpm **12.10.1** (or Corepack capable of selecting that pin), and a running
Docker engine with Linux containers for `postgres:18.6`. No live Clerk
configuration or persistent development database is needed for offline checks.
The first restore/browser setup requires network access to package/image and
Playwright registries. On Linux, installing missing Chromium prerequisites may
need sudo; GitHub's Ubuntu runner supplies it.

The script uses the existing `.tools\dotnet`, `.tools\cli-home`,
`.tools\nuget-packages`, `.tools\node-v24.21.0-win-arm64`, and
`.tools\playwright` when available in this Windows worktree. It never installs
global SDKs, changes global PATH, or assumes another shell's environment.
An explicit `PLAYWRIGHT_BROWSERS_PATH` takes precedence. CI bypasses private
tool discovery and uses pinned setup actions. Exact tool versions are checked.
The helper restores its process environment and location even on failure.

Verification runs locked .NET restore, Release build and all MTP tests; frozen
pnpm install; two schema/client generations with byte-for-byte and independent
worktree/index-to-HEAD drift checks; lint, typecheck, unit tests, format check and
static build; then **all default offline Playwright projects**. Missing/unlaunchable Chromium
triggers pinned browser installation (with Linux system dependencies).
Any failed command returns nonzero; nothing is skipped on test failure.
Supply build values in the invoking process, not just `.env.local`.

The drift check rejects incorrect staged schema/client blobs even if regeneration
has restored the worktree to HEAD. It never stages or repairs files automatically.
Verification also runs the focused regression; run it independently with:

```powershell
pwsh -NoProfile -File scripts\test-contract-drift.ps1
```

This creates only the named `artifacts\task-9-contract-drift-fixture` Git
repository, refuses an existing fixture, and removes only its own fixture on
completion/failure. Seven cases cover clean state and, for each generated file,
unstaged, staged-and-worktree, and index-only drift. Each invocation checks the
index SHA-256 is unchanged. No developer index/reset or live resources are used.

For individual commands, put the pinned tools on PATH in the current process:

```powershell
# Only needed when using the existing Windows worktree-private installation:
$env:PATH = "$PWD\.tools\node-v24.21.0-win-arm64;$env:PATH"
```

```powershell
corepack pnpm@12.10.1 --dir web install --frozen-lockfile
corepack pnpm@12.10.1 --dir web run test
corepack pnpm@12.10.1 --dir web run typecheck
corepack pnpm@12.10.1 --dir web run lint
corepack pnpm@12.10.1 --dir web run format:check
corepack pnpm@12.10.1 --dir web run build
corepack pnpm@12.10.1 --dir web run test:e2e
```

`dev` starts the local Next.js development server. `test` runs the Vitest unit
suite only; Playwright specs are excluded. `test:e2e` runs offline checks against
the **existing `out` export** plus the separate mocked browser fixture.
`test:e2e:clerk` exclusively selects real development-Clerk acceptance checks
and fails before starting a browser if approved configuration is missing.
`format` and `format:check` use Prettier.

Pass test selectors directly after the script name, without an extra `--`:

```powershell
corepack pnpm@12.10.1 --dir web run test tests\api-keys.test.tsx
corepack pnpm@12.10.1 --dir web run test:e2e --project static-export
```

With pnpm 12, an extra `--` is forwarded to the test runner and can prevent
options/selectors from being interpreted as intended.

Only one dependency lock, `pnpm-lock.yaml`, is maintained. Do not use npm install.
The private `tooling/eslint` workspace isolates the lint compiler from the app.

Pre-commit excludes `web` and the generated `api\Api\openapi.json` from the root formatter.
Web changes run whole-workspace local `scripts\check-web.ps1` hooks using the
same pinned tool discovery, with no filenames passed to the runners. Install
dependencies first; hooks never restore or bypass checks. The format hook
checks rather than rewriting; use `pnpm run format` to apply formatting.

`.github\workflows\foundation.yml` runs this verification on pull requests and
pushes to `main`, with `contents: read`, synthetic public build values, no secrets,
deployment, or artifact uploads. The separate [manual Pages workflow](../docs/cutover.md#manual-pages-release)
requires explicit opt-in and protected release configuration. Passing the
foundation checks is not deployment approval.

### Verified version baseline

| Dependency                                        | Version                     |
| ------------------------------------------------- | --------------------------- |
| Node / Node types / pnpm                          | 24.21.0 / 24.19.1 / 12.10.1 |
| Next.js / eslint-config-next                      | 16.4.6                      |
| React / React DOM / their types                   | 19.3.0                      |
| Application TypeScript                            | 7.0.2                       |
| ESLint / lint-only TypeScript / typescript-eslint | 9.39.5 / 6.0.3 / 8.71.1     |
| MUI material, icons, Next.js integration          | 9.4.0                       |
| Emotion react, cache / styled                     | 11.14.0 / 11.14.1           |
| Clerk testing                                     | 2.2.43                      |
| Clerk React client (direct dependency)            | 6.17.6                      |
| TanStack React Query                              | 5.104.1                     |
| swagger-typescript-api                            | 13.13.0                     |
| Vitest / Vite / React plugin                      | 5.0.3 / 8.3.3 / 6.1.2       |
| Testing Library react / dom / jest-dom            | 16.3.3 / 10.4.2 / 7.0.1     |
| jsdom / Playwright / serve                        | 30.1.2 / 1.63.0 / 14.2.6    |
| Prettier                                          | 3.9.9                       |

Compatibility deviations from the researched baseline, verified 2026-10-07 UTC:

- ESLint **9.39.5**, not 10.12.0: Next's React 7.37.5 and JSX accessibility
  6.10.2 plugins declare peers supporting ESLint 9, not 10.
- `typescript-eslint` **8.71.1** requires TypeScript `>=4.8.4 <6.1.0`.
  The lint workspace uses **6.0.3** and disables resolution of peers from the
  workspace root, not peer validation. The app, generated contracts, and
  Next build still use **7.0.2**. Overrides keep the parser/plugin family at
  the same supported patch; no widened peer ranges or ignored peers are used.
- Playwright **1.63.0**, not 1.64.0: 1.64.0 was published at
  `2026-10-07T20:44:27.702Z`, inside the package manager's release-age quarantine
  during implementation. Clerk testing accepts `@playwright/test: ^1`.

Strict peer and 24-hour release-age checks remain enabled. The only build-script
allowance is exact-version `unrs-resolver@1.12.2`, the TypeScript import
resolver's native binding. Its postinstall delegates to `napi-postinstall`
to prepare the platform package. No blanket lifecycle-script approval is used.
Generated client and lockfile formatting are owned by their generators and are
excluded from Prettier rather than rewritten by hand.

Registry evidence: [React lint peers](https://registry.npmjs.org/eslint-plugin-react/7.37.5),
[accessibility lint peers](https://registry.npmjs.org/eslint-plugin-jsx-a11y/6.10.2),
[TypeScript parser peers](https://registry.npmjs.org/@typescript-eslint/parser/8.71.1),
[Playwright release history](https://registry.npmjs.org/@playwright/test).
The release-age policy is documented in
[pnpm's dependency resolution settings](https://pnpm.io/settings/dependency-resolution#minimumreleaseage).

## Generated API boundary

The .NET public contract is exported without live Clerk credentials:

```powershell
$env:ALIZEP_OPENAPI_OUTPUT = Join-Path (Get-Location) 'api\Api\openapi.json'
dotnet test --project api\Api.Tests\Api.Tests.csproj -- --filter-class '*OpenApiTests'
corepack pnpm@12.10.1 --dir web run api:generate
```

Use the pinned repository .NET SDK. The test runner is Microsoft.Testing.Platform,
so use `--project` / `--solution`, not positional test project arguments.
Commit `api\Api\openapi.json` and `web\lib\generated\api.ts` together. The generator's
programmatic option is `fileName`, not CLI `name`; it cleans only its generated
output directory. Never hand-edit generated code.

```ts
import { createApi } from "@/lib/api";

const api = createApi(apiBaseUrl, getClerkToken);
const { data } = await api.identity.getMe({ signal: abortController.signal });
```

Generated calls return a typed `HttpResponse` with `.data`, not an unwrapped DTO.
Pass the required `Idempotency-Key` for ledger administration POSTs through
the generated client's request parameters, for example
`{ headers: { "Idempotency-Key": commandId } }`. Generate a UUID for each
command and reuse that UUID if you retry the same command.
`createApi` fetches a fresh token for each call, sends nothing if it is absent,
and injects the bearer header. It preserves caller abort signals and network
errors, validates error JSON/ProblemDetails and string-array field errors, and
never retries mutations automatically. `ApiError` exposes HTTP `status`, a
validated `message`, optional string `code`, and `fieldErrors`. Treat all error
text as plain text, never HTML. The public contract distinguishes Clerk-only
operations from the organisation-read bearer-or-API-key alternative; this
browser adapter uses Clerk tokens only.

Always use `createApi` rather than constructing the generated client directly.
Its maintained request adapter normalizes record, `Headers`, and tuple-array
headers before the generated merge, preserving correlation/idempotency headers.
The body formatter still owns `Content-Type`, and authentication replaces any
caller Authorization value. The adapter also rejects the generated parser's
captured successful-response body failures: abort/network errors retain their
identity, and malformed success JSON becomes an explicit `ApiError`. Valid JSON
retains the typed response envelope; bodyless 204 revocations are not decoded.
Caller signals and generated `cancelToken` cancellation are composed in the
authored adapter, including through response-body reads. `abortRequest(token)`
cancels all pending requests sharing that token without disabling caller or
`useApi` identity/unmount cancellation. Token ownership is released on every
completion/failure; tokens may safely be reused. These
fixes live in authored code and survive regeneration without editing its output.

## Clerk and static export

`AuthProvider` uses the public `ClerkProvider` from **`@clerk/react` 6.17.6**,
inside a client component. All hooks and Clerk controls use that same SDK.
This version was originally installed under the pinned Next SDK; it is now an
explicit dependency with the existing strict peer/release-age policies.

The initially attempted `@clerk/nextjs` 7.9.11 provider failed the actual
production build with **“Server Actions are not supported with static export.”**
Even without `dynamic`, its client wrapper imports `invalidateCacheAction`.
The generic [React ClerkProvider](https://clerk.com/docs/react/reference/components/clerk-provider)
does not use Next server actions, server auth, middleware, or a proxy. The
unused direct Next SDK dependency was subsequently removed with the pinned
package manager; the React SDK and Clerk testing dependency remain.
No private SDK entry points or undocumented bypasses are used.

Clerk sign-in and organisation switching/profile controls use modals; embedded
organisation creation/profile views use `routing="hash"`. Redirects target
existing static routes. No catch-all routes or request-time rendering are
required. MUI uses `@mui/material-nextjs/v16-appRouter` and a system-font theme.
Clerk itself owns organisation membership/role management.

## Identity and organisation lifecycle

Each business uses its own Clerk organisation. Dashboard and Settings let
an admin save its accounting currency and time zone once. The API derives
the organisation from the active session; users never create or choose a
separate accounting space. Existing organisations keep their accounts.

`Providers` keys the entire query/UI subtree by Clerk loading/sign-in state,
user, session, organisation, and role. A change unmounts local drafts and pending
mutation UI, cancels queries, and clears both query and mutation caches.
Queries include the Clerk user/organisation in their keys and pass TanStack's
`AbortSignal` to the generated method. Late responses cannot populate the new
identity's cache. The returned Clerk ID must match the active organisation.

`useApi` memoises the maintained `createApi` adapter, requests a fresh Clerk
token with the captured `organizationId` and `skipCache: true`, combines caller
and lifecycle abort signals, and rejects calls through obsolete clients.
It preserves generated types and the `HttpResponse.data` envelope. Unmounting
also aborts pending creation requests; cancellation cannot undo a write already
accepted by the backend, so revisit the old organisation to check its state.

Only `404 / organisation_not_initialised` offers admin onboarding. Members and
unknown roles cannot create through the UI; backend authorisation remains
authoritative, and 401/403/other 404/503/network failures have distinct recovery
states. Creation accepts 200/201; conflicts never replace existing settings.
Configuration is read-only after creation. Admin settings render integration-key
management for the organisation returned by `OrganisationBoundary`, never an
organisation ID from a URL or draft. Members and unknown roles have no key controls;
the API independently enforces Admin access to listing, creation and revocation.

### Integration-key safety

Names require 1–100 trimmed characters and at least one independent read/write
scope. Errors are accessible plain text, submissions are disabled while pending,
and creation is never automatically retried. A lost response can mean a write
was accepted: inspect metadata and revoke unwanted keys before retrying.

Creation calls `useApi` directly, not a query/mutation: raw response tokens stay
only in component-local state, never query/mutation caches, storage, URLs, logs
or analytics. Metadata queries whitelist summary fields. Requests use `no-store`
and abort signals. The secret has a synchronous render ownership check; the
manager is keyed by organisation and Clerk identity/session/role, supplementing
the existing Providers lifecycle. Unmount aborts mutations, and late responses
cannot reveal an old organisation's secret, even after switching back.

“Copy this key now. It will not be shown again.” is accompanied by explicit
copy and dismissal actions. Copy failure offers manual selection. Dismissal,
scope changes, logout, unmount and successful revocation of the displayed key
remove the reveal. Copying deliberately leaves the credential in the user's
clipboard; the app does not silently copy or clear the system clipboard.
Revocation requires a labelled confirmation dialog with safe initial Cancel
focus, retains history, reports errors and refreshes metadata. The account chart
shows native and book balances as returned by the API. Admins can create,
archive and restore accounts. Members have read-only access.
The exchange-rate schedule shows base units per foreign unit. Admins preview
new rates, replacements and retirements before confirming them. A stale
proposal requires a new preview. All effective timestamps on this screen are UTC.
When the synchronous limit is exceeded, **Queue preview** requests a private
calculation if correction workers are enabled. Keep the preview ID: the same
Admin can use **Find a background rate preview** to check progress, resume an
exhausted delivery or review the impact later. Queuing does not publish a rate.
Retry a lost queue or confirmation response in the open dialog to reuse its key.

Use Transactions to search by exact reference and inspect posted entries.
Select **Broader search** before submitting to match part of a group reference,
description, journal notes, statement reference, posting account name or code, or a full
account UUID. Text matching is case-sensitive. Clear the field and submit
to show all groups. Search returns the whole matching group, not just the
matching line. The date order and details use the list's ledger revision.
Admins can add a group description, notes on each event and separate statement
references on each fee. **Append event** adds one event to the displayed
group without creating a second group. Review the group ID and event before
posting. Historical appends use the same explicit replay and queue choices.
Admins can review a group of events, post it and retry an uncertain submission
with the same command key while the review remains open. For a collection or
expense, **Correct amount** replaces only the amount after a reason and review.
The original effective instant, accounts, fees, rate settings and provider
references are preserved. The API checks the journal version and linked refunds.
Use **Edit details** for a full journal replacement. Review the effective
instant including offset, wallets, category, consideration, fees, references
and notes. Provider identities and return links are preserved. Group reference
and description are not journal fields and cannot be rewritten by a correction.
For linked changes within a group, use **Include in correction** on each
journal, then review the selected details, amounts or voids together. Include
linked returns when changing the source category even if amounts stay fixed.
A single reason
and idempotency key cover the entire correction, up to 50 journals.
Refunds and fee recoveries accept an optional UTC time. Leaving it blank
uses the instant you open review. If the wallet has later activity, choose
**Post and recalculate** to confirm historical replay explicitly.
If a correction exceeds the immediate replay limit, **Queue correction**
submits it separately on installations with correction workers enabled.
After **Post and recalculate** reaches the same limit, **Queue transaction**,
**Queue refund** or **Queue fee recovery** submits the reviewed historical
request to that worker. Each queue action requires separate confirmation.
Acceptance does not update balances. Track the job in Transactions or use
**Find a background correction** with its ID. Admins can also find IDs in
Settings audit history and resume exhausted deliveries. A stale revision
requires a new review against the latest journal versions.
Reports shows
the last published daily movements for an organisation-local day, with the
source and ledger revisions displayed separately. Admins can publish a
completed day. Subsequent pages use the same publication identifier. When the
API enables background reporting, Admins can queue a day or resume a failed
job. Members can follow progress by selecting the same day. The last published
report stays visible until the replacement is ready.
Monthly operating results use a complete set of daily publications at one
revision. Select **View month** again to check for a newer complete report.
Dashboard shows **All-time results** at the wallet revision, independent of
which days or months have been published. Refresh balances to pick up new
postings and corrections. Realised FX is separate from operating profit.
Dashboard and Reports share the income, expense and operating profit trend
chart. Select a measure to compare days; the table below retains the exact
amounts. The dashboard is read-only. Use Reports to manage publication.
With report jobs enabled, Admins can **Queue missing days** for a completed
month. Progress tracks the accepted revision even if later postings arrive.
Admins can resume each failed day directly from the selected revision.

In Accounts, open a wallet statement and enter a UTC instant to **Value
wallet**. The valuation uses the displayed statement revision, independently
of the selected statement date range. Reporting values do not post FX.

Admins can open **Show audit history** in Settings to browse organisation
events, including integration-key administration and report activity. Times
use the organisation time zone. Members cannot request this history.

## Environment and presentation

Environment placeholders are provided in `.env.example`. From the worktree
root, copy them only if you do not already have local settings:

```powershell
if (!(Test-Path web\.env.local)) {
  Copy-Item web\.env.example web\.env.local
}
```

Next.js automatically loads `web\.env.local` for `dev` and `build`. The included
synthetic publishable key allows static builds, but cannot sign in or access
private data. Replace it with your Clerk key when ready; do not disable
authentication or use a mock session to work around the placeholder. Local
environment files are ignored by Git. Existing process environment variables
take precedence over dotenv values.

Set these values before `dev` or `build`:

- `NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY`: your Clerk frontend publishable key.
- `NEXT_PUBLIC_API_URL`: absolute HTTPS API base URL; explicit HTTP loopback
  (`localhost`, `127.0.0.1`, or `[::1]`) is allowed for local development only.
  Credentials, query strings, fragments, and relative URLs are rejected.
  There is no localhost or production API fallback.

Both values are embedded at build time. Rebuild to change them, configure the
backend's exact allowed frontend origin, and deploy only with a real Clerk
publishable key. Never put backend Clerk secrets or API credentials in
`NEXT_PUBLIC_` variables.

The dark shell uses Material UI and system fonts without a remote font download.

### Alizep logos

Use the [approved SVGs in the repository's assets directory](../assets) for
new frontend work. Choose the variant based on the space available:

| Asset                                                           | Use                                                                    |
| --------------------------------------------------------------- | ---------------------------------------------------------------------- |
| [Full logo](../assets/04-accounting.svg) (567 × 256)            | Sign-in, onboarding and expanded navigation where the name is legible. |
| [Standalone mark](../assets/04-accounting-mark.svg) (256 × 256) | Collapsed navigation, small screens and favicon artwork.               |

Keep the original proportions and colours (`#33203F` and `#E9A21A`). On the
dark shell, use a light backing so the purple artwork stays visible.

Give both the full logo and the standalone mark a meaningful accessible name
when they convey information. For an `<img>` that identifies the brand, use
`alt="Alizep Accounting"`. If the image is the only content of a link to the
home page, use `alt="Alizep Accounting home"`. Use `alt=""` only when the image
is decorative or the same information is already available in adjacent text.

The root `assets` directory is **not** served by Next.js. When wiring a logo
into the UI, include it in the static build and verify the image resolves from
`web/out` without a Worker or a GitHub URL. The existing coin icons in
`web/public/img` are not the source artwork for the new branding.

### Mock and live verification boundaries

Unit tests mock Clerk only in test files. `tests/browser` is a separate Vite
fixture whose test-only alias supplies Clerk hooks/controls; it is not a Next
route and is absent from `out`. It uses the real UI, query providers, and
`createApi` transport with browser-intercepted API responses. To serve it:

```powershell
corepack pnpm@12.10.1 --dir web exec vite --config tests\browser\vite.config.ts
```

The fixture is at `http://127.0.0.1:4178/tests/browser/index.html`, with test
parameters `scenario=loading|signed-out|no-org|member` and
`page=home|onboarding|settings`. It is not an authentication acceptance test.
Real Clerk sign-in, organisation switching,
membership changes, and hosted component layout require live configuration and
remain unverified; no Clerk resources were provisioned.

### Durable offline browser checks

From the worktree root, use the private toolchain and browser installation:

```powershell
$env:PATH = "$PWD\.tools\node-v24.21.0-win-arm64;$env:PATH"
$env:PLAYWRIGHT_BROWSERS_PATH = "$PWD\.tools\playwright"
$env:NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY = 'pk_test_' + [Convert]::ToBase64String(
  [Text.Encoding]::UTF8.GetBytes('offline.example.test$'))
$env:NEXT_PUBLIC_API_URL = 'https://api.alizep.test'
& .\.tools\node-v24.21.0-win-arm64\corepack.cmd pnpm@12.10.1 --dir web run build
& .\.tools\node-v24.21.0-win-arm64\corepack.cmd pnpm@12.10.1 --dir web run test:e2e
```

`playwright.config.ts` selects **only `foundation.spec.ts`**, even when invoking
`playwright test` directly. Its `static-export` project starts `serve out` on
4173, without SPA fallback or server reuse. It checks 200 responses, real
rendered shell/route headings and query-string reloads for all four routes;
unknown routes return 404. External Clerk requests are aborted, not replaced
with fabricated sessions. This proves routing/rendering, **not authentication**.

The `mock-desktop` (1280×900) and `mock-mobile` (390×844) projects start the
test-only Vite fixture on 4178. They exercise the actual settings page,
OrganisationBoundary, Providers, `useApi` and generated transport against mocked
Clerk hooks/HTTP. They cover admin success/error flows, confirmation focus and
Escape, clipboard actions, readonly/absent identities, switching/logout and
horizontal overflow. Screenshots under `test-results` are explicitly **mock UI
evidence**, containing only fixed noncredential strings. The fixture is never
aliased into Next or included in the export. Playwright owns and stops both
servers; occupied ports fail rather than silently reusing another process.

### Deferred live Clerk acceptance

Live Clerk acceptance is **explicitly deferred until you fill the environment
variables**, as requested. It is not a passing test and does not block continued
offline development. Mock tests and a static build are not a substitute. Do not
create Clerk applications, identities or memberships to satisfy the tests
without approval.

Copy `.env.clerk.example` to `.env.clerk.local` without overwriting existing
settings. This optional file includes backend test credentials, so it is kept
separate from the browser's `.env.local`; Next.js does not load this custom name.
Replace every placeholder and explicitly opt in before running live tests:

```powershell
if (!(Test-Path web\.env.clerk.local)) {
  Copy-Item web\.env.clerk.example web\.env.clerk.local
}
```

After obtaining approval, supply these environment values in the invoking
process (never commit credentials):

- `ALIZEP_E2E_APPROVED=development`: explicit approval to use the listed existing
  development resources, including creating test sign-in tickets/sessions.
- `NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY`: real `pk_test_` development key.
- `CLERK_SECRET_KEY`: matching development backend key (`sk_test_`), never public.
- `NEXT_PUBLIC_API_URL`: reachable development API; configure its exact allowed
  browser origin as `http://127.0.0.1:4173`.
- `ALIZEP_E2E_EMAIL`: existing Admin email.
- `ALIZEP_E2E_MEMBER_EMAIL`: distinct existing Member email.
- `ALIZEP_E2E_ORGANISATION_ID`: existing mapped organisation; both users must
  already have the respective Admin/Member memberships.
- `ALIZEP_E2E_OTHER_ORGANISATION_ID`: another existing mapped organisation where
  the Admin already has Admin membership, for switching isolation.

Rebuild `out` with these real public values, then run:

```powershell
& .\.tools\node-v24.21.0-win-arm64\corepack.cmd pnpm@12.10.1 --dir web run build
& .\.tools\node-v24.21.0-win-arm64\corepack.cmd pnpm@12.10.1 --dir web run test:e2e:clerk
```

Alternatively, Node 24 can load the live file explicitly. From `web`, using the
pinned Node on PATH and with conflicting process variables removed:

```powershell
node --env-file=.env.clerk.local node_modules\next\dist\bin\next build
node --env-file=.env.clerk.local node_modules\@playwright\test\cli.js test --config=playwright.clerk.config.ts
```

Unedited templates are deliberately rejected before a live request. The
ordinary offline verification script still takes public build values from its
invoking process, as documented above; it never loads the live-test secrets.

This uses a separate `playwright.clerk.config.ts`; ordinary unit/offline CI never
selects it. Configuration rejects production keys, synthetic build keys, missing
approval and duplicate identities/organisations. Global setup reads actual
Clerk users, organisations and paginated memberships before `clerkSetup`
(`dotenv: false`); it never creates resources or changes memberships. The suite
checks the browser's actual publishable key, backend `/v1/me` role and current
organisation mapping, so stale/synthetic exports and unmapped organisations fail.

The two live scenarios cover Admin static-route navigation/reload, organisation
switching and logout; Member UI restrictions and crafted GET/POST/DELETE denials
(403) before/after renewal. The POST deliberately has an invalid body and DELETE
uses an impossible key ID, so a broken policy fails without creating/revoking a
real credential. Each scenario deliberately waits **70 seconds** to cross the
60-second token lifetime plus five-second skew, verifies actual API calls use
new token fingerprints/issued-at times, and reloads the mapped organisation.
Configure Clerk JWT lifetime to at most 60 seconds. No bearer token is printed
or persisted; live screenshots, video, traces, and saved authentication state
are disabled. The suite does not claim testing the hosted membership editor or
revocation propagation of a live membership change.

## Existing coin icon attribution

- https://www.svgrepo.com/svg/515597/coin
