# Alizep release and financial cutover

**No production cutover is approved.** This procedure separates testing a
build, deploying a revision and authorising financial writes. Each requires
its own evidence. Keep production data, credentials and rehearsal outputs in
the approved restricted environment, never in Git or a PR.

## Before scheduling the freeze

The release owner records the reviewed commit, green checks for that commit,
API image digest, Pages deployment identifier, previous known-good versions,
database schema version, backup identifier and decision makers. Name an
operator for each writer, an accounting reviewer and a rollback owner. If
any writer cannot be stopped and verified, postpone the freeze.

1. Run the [offline checks](../README.md#development) and the
   [approved development Clerk acceptance](../web/README.md#deferred-live-clerk-acceptance)
   separately. Verify organisation switching, Member restrictions, revoked
   keys and webhook processing. A synthetic export is not a release artifact.
2. Rehearse restoring a consistent legacy backup into an isolated environment.
   Inventory source records, including hidden accounts, deleted-record
   evidence, parent links, identity mappings and rate intervals. Record
   source counts, snapshot boundary, mapping version, import duration and
   measured restore time. A timestamp-only delta misses deletions.
3. Rehearse the import twice against the same source. Require deterministic
   identifiers, no duplicate postings and identical reconciliation evidence.
   Every record needs a mapping, an approved non-posting explanation or an
   explicit exception. Missing acquisition values and ambiguous groups need
   accounting review. Never supply a guessed rate to make the totals match.
4. Compare [native wallet evidence](../scripts/migration/README.md) at
   historical cutoffs and freeze time. Independently check journal balance,
   account ownership, refund links, book values, realised FX, rates, report
   buckets and checkpoints. Verify the 7,210 sale, 7,000 cost and 72 + 70 fees
   yield 68 operating profit. Check 456 NGN carried at 228 XAF values at
   273.60 XAF at 0.6 without creating a posting.
5. Require an approved resolution for material exceptions. Verify the
   [replay and performance requirements](superpowers/specs/2026-12-19-phase-2-ledger-and-currency-design.md#5-write-boundary-corrections-and-replay)
   at representative scale. **The synchronous replay ceiling is not a
   launch-ready fallback.** Report publication jobs are not journal replay.
   Exercise the optional correction worker for replacements, voids,
   historical groups and appends, and private rate previews. Verify both
   job flags, delivery recovery, stale-revision rejection and confirmation
   by the initiating Admin before cutover. Queue acceptance alone is not
   evidence of publication.

Set the maintenance window from measured freeze, backup, import,
reconciliation, smoke-test and rollback times. Record a latest abort time.
No rehearsal or approval is implied by this document.

## Validate the release candidate

Use a trusted checkout and separately approved resources. Keep the ordinary
PR workflow credential-free; do not give preview builds production access.

| Surface | Operator check |
| --- | --- |
| Cloudflare Pages | Build `web` with the approved `NEXT_PUBLIC_API_URL` and `NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY`. Publish only `web/out`, not a server build. Restrict previews and verify direct route reloads, a real 404 and Clerk return URLs. Confirm browser requests reach the intended API origin. |
| Cloud Run | The backend operator uses the reviewed `api/Api` image, port 8080 and [runtime configuration](../api/README.md). Match exact browser origins in Clerk `azp` and CORS, use HTTPS, and verify the webhook signing secret. Do not assume a sample hostname is configured. |
| PostgreSQL | Verify direct or session-affine connections, backup restoration and schema compatibility with both revisions. One designated migration operator applies the reviewed EF migrations once, outside service startup. Check migration history independently: `/health/ready` tests connectivity only. |
| Jobs | Use distinct Google task and recovery identities, exact service audience, ADC and queue-scoped enqueue and act-as permissions. Confirm Scheduler invokes recovery every minute. Verify a 90-second worker budget, 120-second delivery deadline, three-minute worker lease and five-minute redispatch. Record tested concurrency, dispatch rate, retry policy, database headroom and alert ownership. |
| Observability | Check `/health/live`, `/health/ready`, production OpenAPI absence, trace IDs, error rates, queue age, failed jobs and database saturation. Confirm logs and alerts contain no tokens, key material or financial payloads. |

In an approved isolated organisation, exercise duplicate submissions, a linked
refund, a historical correction and a multi-chunk report. Interrupt dispatch,
observe recovery and verify no partial report becomes visible. Test application
rollback with the upgraded schema before the maintenance window. Do not
perform synthetic writes in a customer ledger.

Before enabling `ReportJobs__CorrectionsEnabled`, verify every running API
revision reads `PublishedValuations`, including the version intended for
rollback. In an isolated rehearsal, queue a correction over 1,000 events.
Keep reading the pinned original revision while the worker stages chunks.
Confirm a competing ledger write makes the job stale without publishing any
part of it. Review and submit a new command against the updated ledger, then
verify its published revision, balances, statements, audit trail and prior
revision. An accepted receipt alone is not evidence of publication.

Apply migrations through `RatePreviewIdentity` before running this worker.
Every serving and rollback revision must distinguish rate previews from
corrections, preserve staged historical insertions and resolve published
quotes through `RatePointId` or `ProposedRateId`. Do not mix older workers
with these jobs. In the isolated rehearsal, check that an unconfirmed preview
leaves balances and rates unchanged, another Admin cannot inspect or confirm
it, and a retry with the original confirmation key publishes only once.
Verify historical rate references after publication. The schema refuses to
drop preview identities even for failed or completed previews; never delete
job history to force a downgrade. Use a compatible application rollback.

## Manual Pages release

The `pages.yml` workflow has no push or PR trigger. Leave the repository
variable `ALIZEP_PAGES_RELEASE_ENABLED` unset until an operator has approval
and has configured all of the following:

- An existing Cloudflare Pages Direct Upload project with production branch
  `main`, no automatic Git deployment and the approved custom domain.
- A GitHub `pages-production` environment restricted to `main` with required
  reviewers, self-review disabled and no bypass. Scope the Pages Edit token
  to the intended Cloudflare account and store it **only** as environment
  secret `CLOUDFLARE_API_TOKEN`. Do not put production secrets at repository
  scope.
- Environment variables `CLOUDFLARE_ACCOUNT_ID`, `CLOUDFLARE_PAGES_PROJECT`,
  `NEXT_PUBLIC_API_URL` (exact HTTPS origin) and
  `NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY` (production publishable key).

Once separately authorised, set the repository variable to `true`, dispatch
**Release static web to Cloudflare Pages** on `main` with the full reviewed
SHA and require approval for that specific release. A skipped job is not a
deployment. The workflow requires passing main CI, rebuilds with the public
values, verifies the static export and checks the main head again before upload.
Use the recorded Cloudflare deployment ID to verify the live site, then
disable the repository switch. This workflow does not deploy Cloud Run, change
the database or enable financial writes.

## Freeze and decision

1. Obtain explicit cutover approval. Record the UTC freeze time. Stop legacy
   web writes, direct API clients, integrations, scheduled jobs, queues and
   legacy deployment automation. Drain in-flight requests. Verify stable
   source counts and no new writes. Keep the new system write-blocked too.
2. Take the final consistent backup and record its immutable identifier.
   Repeat the rehearsed import and every reconciliation gate above. Retain
   the frozen source read-only. If checks fail or the abort deadline is
   reached, stop; do not switch producers.
3. With writes still blocked, verify the target deployment, read access,
   organisation memberships, financial totals, report revisions and producer
   configuration. Record the release owner's and accounting reviewer's
   go/no-go decisions. Do not infer approval from a passing workflow.
4. Only after approval, switch the browser and producers, confirm the
   intended domains and allow new writes. Record the first accepted write
   and revision. Verify agreed real activity by reference, receipt, balances
   and audit history. Monitor errors, duplicate suppression and job backlog.

## Recovery decision

- **Application regression, compatible data:** roll back only the failing
  Pages or Cloud Run revision after checking API, schema and queue-message
  compatibility. Do not automatically reverse EF migrations or restore data.
- **Before any new writes:** block traffic, prove no new command committed
  (including background work and ambiguous responses), and obtain rollback
  approval before restoring the frozen legacy routing and writers. Ensure
  only one system can accept writes.
- **After a new write, or if uncertain:** stop both sets of writers. Preserve
  target data, revisions, receipts, queue state and producer logs. Reconcile
  all changes since the freeze before approving a forward repair or a tested
  reverse migration. A DNS change or pre-cutover restore alone loses data.
