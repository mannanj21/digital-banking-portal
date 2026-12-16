# Implementation progress

The [master guide, section 11](01-Master-Design.md#11-implementation-plan-and-completion-gates) defines the delivery order and completion gates. The [decision log](10-Decision-Log.md) records engineering choices.

| Phase | Status |
| --- | --- |
| 0. Design freeze | Owner-approved baseline in the master guide |
| 1. Project foundation | Complete. Local acceptance passed on 8 December 2026. |
| 2. Identity and security | Complete. Local acceptance passed on 8 December 2026. |
| 3. Customer and products | Complete. Local acceptance passed on 8 December 2026. |
| 4. Applications and KYC | Implemented. The isolated integration acceptance suite passed on 8 December 2026. |
| 5. Reviewer workflow | Complete. Local acceptance passed on 8 December 2026. |
| 6. Notifications and jobs | Complete. Local acceptance passed on 8 December 2026. |
| 7. Ticketing | Complete. Local acceptance passed on 8 December 2026. |
| 8. Offline AI foundation | Complete. Local acceptance passed on 9 December 2026. |
| 9. Live AI and evaluation | Targeted Groq checks passed, including a free-form follow-up, an approved-loan terms question and a security reminder. The current full 31-case live benchmark and model comparison remain open. [Latest evaluation](../evaluation/reports/2026-12-16-assistant.md) |
| 10. Hardening and demo | The four-role walkthrough and isolated local journeys are available. Broader common and breached-password screening remains open. [Security review](04-Security-Design.md#phase-103-asvs-self-check) |
| 11. AWS deployment | Deployed to AWS Mumbai on the Free plan. Restricted HTTPS, SES verification, S3 scanning and review, live Groq and isolated Gemini fallback, restart and restore passed. [Hosted checks](09-Deployment.md#hosted-demo) |

The phase-by-phase entries below preserve the checkpoints and test counts recorded at the time. The [report index](../evaluation/reports/README.md) tracks subsequent assistant changes.

## Phase 1 acceptance

| Check | Command or evidence | Result |
| --- | --- | --- |
| Restore locked NuGet dependencies and audit advisories | `dotnet restore BankingPortal.sln --locked-mode` | Passed |
| Compile API and run HTTP contract tests | `dotnet build BankingPortal.sln -c Release --no-restore`, `dotnet test BankingPortal.sln -c Release --no-build` | Build passed with zero compiler warnings. 4 tests passed. |
| Verify C# formatting and migration snapshot | `dotnet format BankingPortal.sln --verify-no-changes --no-restore`, `dotnet ef migrations has-pending-model-changes --project backend/src/Banking.Api --configuration Release --no-build` | Passed |
| Compile TypeScript and bundle React | `npm run build --prefix frontend` | Passed on the host and in the Linux image |
| Lint and test the frontend | `npm run lint --prefix frontend`, `npm test --prefix frontend` | Lint passed. 5 tests passed. |
| Audit the frontend dependency tree | `npm audit --prefix frontend --audit-level=high` | 0 vulnerabilities reported |
| Run a secret scan | Gitleaks v8.30.0 on the project source files | Passed |
| Start with a fresh PostgreSQL volume and apply migrations | `docker compose up --build --wait --wait-timeout 120` | PostgreSQL and API became healthy. Migration exited successfully. |
| Verify same-origin frontend, health, and ProblemDetails | `node infrastructure/local/smoke.mjs http://localhost:8080` and headless Chrome | Passed. Chrome rendered **Portal online**. |
| Verify runtime role privileges | `infrastructure/local/check-runtime-permissions.sql` using a TCP connection as `banking_runtime` | Passed |
| Verify structured logging | Send a synthetic URL marker and inspect the API container's log fields | Passed. Correlation ID, endpoint name and status present. Synthetic path and query text absent. |
| Reapply migrations and check health through database outage and recovery | Compose smoke sequence in the [CI workflow](../.github/workflows/ci.yml) | Migration rerun passed. Readiness returned 503 during the outage and 200 after recovery. Liveness stayed 200. |

The GitHub Actions workflow is configured. These results are from local runs.

## Phase 2 acceptance

| Check | Evidence | Result |
| --- | --- | --- |
| Clean database startup and repeatable migration model | Fresh Compose stack and `dotnet ef migrations has-pending-model-changes` | Passed |
| Customer authentication lifecycle | `identity-smoke.mjs` exercised registration, consent validation, CSRF, secure cookie attributes, Mailpit verification and resets, email change, optional MFA, and sign-out | Passed |
| Session revocation | The isolated suite replayed a rotated synthetic refresh token, checked access-token revocation across sessions, and confirmed five-failure login lockout | Passed |
| Staff administration and role checks | The suite seeded the first Admin, enforced MFA before access, used invitation mail, verified TOTP and recovery-code replay rejection, tested step-up and role denial, and checked MFA-reset and deactivation revocation | Passed |
| Audit and runtime database permissions | Administrator summary assertions and `check-runtime-permissions.sql` executed as `banking_runtime` | Passed |
| Rate limiting | The suite verified registration throttling and observed `Retry-After` on a throttled sign-in | Passed |
| Browser journey | Chrome registered a synthetic customer, followed a Mailpit link, signed in with HttpOnly cookies, rendered the dashboard and signed out | Passed |
| Build, formatting, lint, tests and scans | Release .NET build, `dotnet format`, TypeScript/Vite build, ESLint, locked NuGet restore, npm audit and Gitleaks | 11 backend tests and 5 frontend tests passed. No reported dependency advisories or leaked secrets. |

The acceptance databases are separate from the running development portal. The first administrator for the development database can be created using the environment-only bootstrap command in the [setup guide](11-Demo-Handoff.md#bootstrap-an-administrator-on-an-empty-database).

## Phase 3 acceptance

| Check | Evidence | Result |
| --- | --- | --- |
| Database migration and seed | Started a clean Compose stack, reran migrations, upgraded the development database, and checked the EF snapshot | Passed. Exactly four seeded products served. |
| Customer profile | `customer-smoke.mjs` checked two customers, CSRF, owner-scoped fields, validation, normalized mobile, exact INR, PAN retention and independent email preferences | Passed |
| PAN protection | Unit test verified nonce freshness and account-bound AES-GCM authentication. Integration checks verified masked responses, duplicate rejection across accounts, and versioned ciphertext and HMAC at rest. | Passed |
| Product catalogue and forms | `customer-smoke.mjs` checked public listing and detail, product configuration, conditional nominee rules, allowed choices and rejected unknown fields and amounts outside the configured ranges | Passed for all four products |
| Responsive customer journey | Chrome registered a synthetic customer, saved a sample profile, rendered the masked PAN, and validated a Savings account nominee form at a 390 px viewport | Passed |
| Identity and database permission regression | `identity-smoke.mjs` checked Admin and Support Agent profile denial as well as the existing identity flows. `check-runtime-permissions.sql` verified profile writes and read-only catalogue permissions. | Passed |
| Build, tests, lint and scans | .NET and Vite builds, .NET formatting, ESLint, locked NuGet restore, npm audit and Gitleaks | 24 backend tests and 5 frontend tests passed. No reported dependency advisories or leaked secrets. |

The Phase 3 forms validate product fields through the live API. Phase 4 adds persisted applications, submission checks and KYC uploads.

## Phase 4 acceptance

| Check | Evidence | Result |
| --- | --- | --- |
| Fresh Compose database, storage and scanner | Started the isolated stack, checked runtime PostgreSQL grants, and enabled versioning plus SSE-S3 in MinIO | Passed |
| Draft lifecycle and concurrency | `application-smoke.mjs` checked ownership, partial drafts, idempotent replay, stale versions, concurrent duplicate draft creation, confirmed withdrawal, and creation after withdrawal | Passed |
| Submission and snapshot | The integration suite checked missing profile and docs, age, configured form fields, low-income submission, and frozen masked profile facts after a profile update | Passed |
| Direct upload and immutable scan | Live signed MinIO POST checked allowed origin, exact size and MIME, five-minute expiry, private quarantine, and a later upload to the same key after completion | Passed |
| Document pipeline | Live ClamAV plus file inspection accepted PDF, PNG and JPEG and blocked type mismatch, active PDF content and the harmless antivirus test fixture. Replacement and removal preserved history and the three-attempt limit. | Passed |
| Scanner outage | Stopped ClamAV in the isolated stack, confirmed an upload, observed the generic blocked status, and verified three recorded attempts. | Passed |
| Protected data at rest | Checked the application snapshot and reviewer income shortfall flag using PostgreSQL metadata, and verified `AES256` on a promoted object in MinIO. | Passed |
| Browser journey | Chrome saved a Savings account draft, uploaded three approved samples directly to MinIO, waited for scans and submitted at a 390 px viewport. | Passed |
| Transactional updates | Customer-scoped in-app notices and generic Mailpit email were checked against the application flow | Passed |
| Build, lint and automated tests | .NET and Vite builds, .NET formatting, ESLint, locked packages, EF snapshot verification and Gitleaks | 24 backend tests and 5 frontend tests passed. Gitleaks reported no leaks. |

The development portal was upgraded with its existing PostgreSQL volume and environment keys preserved.

## Phase 5 acceptance

| Check | Evidence | Result |
| --- | --- | --- |
| Runtime grants and schema | Started an isolated Compose stack, checked least-privilege PostgreSQL grants, and compared the EF model with its migration snapshot | Passed |
| Reviewer ownership and state | `reviewer-smoke.mjs` exercised a concurrent claim, masked queue, stale write, release, re-claim and role isolation | Passed |
| PAN and file access | The suite checked step-up for PAN, assignment for both grants, and a 60-second signed download with the expected MIME type, attachment disposition and exact synthetic bytes. Unsigned access was denied. | Passed |
| Correction and approval | The suite confirmed requested-only edits, a new protected profile revision, a newer clean replacement, preserved verification for untouched documents, current-document verification before approval, and terminal immutability | Passed |
| Rejection, reassignment and audit | The suite verified rejection reason enforcement, customer-safe decision details, reviewer deactivation with an open request, preserved correction details, reassignment, and committed access and decision audits | Passed |
| Workflow notices | Checked the persisted information request, resubmission, approval and rejection event types | Passed |
| Browser | Headless Chrome at a 390 px viewport loaded assigned details, revealed and hid synthetic PAN, requested a secure file link and checked the customer role guard | Passed |
| Application and KYC regression | Reran `application-smoke.mjs` on the new image with live MinIO, ClamAV and Mailpit | Passed |
| Build, tests and source scan | .NET Release build, formatting, ESLint, Vite build, and Gitleaks | 24 backend tests and 5 frontend tests passed. Gitleaks reported no leaks. |

The development portal was upgraded in place. Portal health and runtime database grants passed with the existing development volume.

## Phase 6 acceptance

| Check | Evidence | Result |
| --- | --- | --- |
| Deadline boundaries and retry policy | `NotificationPolicyTests` checked UTC boundaries for draft and information-request milestones, terminal-state guards, exponential backoff, and the fifth attempt | Passed |
| Notification ownership and read state | `notification-smoke.mjs` exercised unread counts, CSRF, cross-account denial, mark-one, and mark-all | Passed |
| Deadline worker and email preferences | Dated synthetic drafts exercised expiry, history and audit, restart deduplication, generic SMTP content, opt-out, and mandatory MFA email | Passed |
| SMTP and retention | Stopped Mailpit, observed five failed attempts and payload erasure, restarted mail, and verified cleanup of processed rows older than 30 days | Passed |
| Browser and runtime permissions | Headless Chrome verified the bell, real 30-second polling and mark-all on a 390 px viewport. PostgreSQL verified column-scoped read-state updates and cleanup execution without direct deletion. | Passed |
| Reviewer workflow regression | Reran `reviewer-smoke.mjs` against the Phase 6 image | Passed |
| Backend and frontend verification | Release build, EF migration consistency, formatting, ESLint, Vite build, and Gitleaks | 39 backend tests and 5 frontend tests passed. Gitleaks reported no leaks. |

The existing development database was migrated in place. Portal health and runtime PostgreSQL permissions passed after the upgrade.

## Phase 7 acceptance

| Check | Evidence | Result |
| --- | --- | --- |
| Priority and clock rules | `TicketPolicyTests` covers category boosts, priority caps, all calendar SLA targets, pause/resume, breach preservation, and the 80% threshold | Passed |
| Ticket state and ownership | `ticket-smoke.mjs` checked customer ownership, the five-active-ticket cap for concurrent creation and reopen, exclusive claim, stale writes, confirmation, terminal closure and internal-note exclusion | Passed |
| SLA and scheduled transitions | Live fixtures checked pause/resume through reassignment, unchanged deadlines on release, an independent cycle after reopen, auto-close, 80% alerts and complaint breach routing | Passed |
| Escalations and deactivation | Verified lead-only fraud and senior queues, compliance flag deduplication and resolution, two-reviewer isolation, and reassignment of a waiting ticket after agent deactivation | Passed |
| Application selector scope | Checked that choices are available only for an assigned, active, unlinked ticket and contain only the owning customer's applications | Passed |
| Browser and delivery | Headless Chrome verified customer and agent ticket details at 390 px. Mailpit verified generic links for an agent reply and two resolutions. | Passed |
| Backend and frontend verification | Release build, EF migration consistency, formatting, ESLint, Vite build, and Gitleaks | 50 backend tests and 5 frontend tests passed. Gitleaks reported no leaks. |

The development portal was upgraded in place. Health and runtime PostgreSQL permissions passed with the existing database volume.

## Phase 8 acceptance

| Check | Evidence | Result |
| --- | --- | --- |
| Input and output safeguards | `AssistantPolicyTests` checked planted banking identifiers, token consistency, unknown placeholders, unsupported claims, invalid actions, document binding, partial output, one bounded repair and fail-closed redaction | Passed |
| Offline workflow | `assistant-smoke.mjs` checked scope, CSRF, deduplication, cache reuse, feedback, explicit confirmation, stale-use rejection and synthetic input eligibility using PostgreSQL, Presidio and Mailpit | Passed |
| Freshness at publication | Paused Presidio after the analysis lease was created, changed an internal note, and resumed Presidio. The completed generation returned stale with no usable output. | Passed |
| Failure isolation | Stopped Presidio, confirmed analysis returned unavailable, and sent a normal manual support reply | Passed |
| Browser | Headless Chrome verified the offline label, mobile layout, and an editable draft handoff | Passed |
| Build and verification | Release build, EF migration consistency, formatting, ESLint, Vite build, PostgreSQL grants and Gitleaks | 66 backend tests and 5 frontend tests passed. Gitleaks reported no leaks. |

The development portal was upgraded in place. Portal health and PostgreSQL runtime permissions passed using the existing data volume.

## Phase 9 OpenRouter baseline and local acceptance

| Check | Evidence | Result |
| --- | --- | --- |
| Free-only provider controls | Strict ZDR registry verification, zero price caps, disabled fallback, budget reservations, and bounded timeout or repair. The actual Meta route was rejected with no quota change. | Passed adapter tests and live preflight check |
| Live provider workflow | An assigned agent received a live result, reused it from cache and prepared a human-editable draft | Passed isolated live smoke |
| Offline provider regression | Ownership, cache, draft and confirmation controls, feedback, stale analysis, and manual support during a Presidio outage | Passed isolated mock smoke |
| Live model benchmark | One 30-case baseline, an 11-case targeted run, and a 13-case interrupted rerun. No compatible free route met strict retention requirements at the last catalog check. | Full benchmark gate open. [Evaluation report](../evaluation/reports/2026-12-09-openrouter.md) |
| Build and regression | Release build, EF migration consistency, formatting, ESLint, Vite build, PostgreSQL grants and Gitleaks | 82 backend tests and 5 frontend tests passed. Portal readiness and database grants passed. Gitleaks reported no leaks. |

## Phase 10 subphases

| Subphase | Completion evidence | Status |
| --- | --- | --- |
| Synthetic demo seed | The isolated seed resumed after staff session expiry and then passed a repeat run with the same counts. Verified six staff accounts, 20 customers, 35 applications, 80 current KYC documents, 30 tickets, 120 messages, and four products. The application worker expired the test draft, and the support worker recorded the SLA breach. | Passed |
| End-to-end journey | The expanded `reviewer-smoke.mjs` passed against PostgreSQL, MinIO, ClamAV, Presidio, and Mailpit. Verified the linked KYC support case, mock summary and sentiment, reply draft and agent edit, private notes, replacement and approval timeline, and the separate rejected application. Correction, support reply, approval and rejection notices reached the portal and Mailpit. CI is configured to run the same suite with the labelled mock. | Passed locally with Mock. Live evaluation remains open in Phase 9. |
| Security and reliability | ASVS self-check recorded. Locked NuGet and npm advisories, Gitleaks, HTTP headers, audit startup, runtime database privileges, identity, KYC, PostgreSQL outage and SMTP recovery checks passed. At this checkpoint, 82 backend tests, five frontend tests, lint, formatting and migration consistency passed. [Security review](04-Security-Design.md#phase-103-asvs-self-check) | Local checks passed. Broader password screening remains open. Hosted evidence is recorded separately. |
| Demo handoff | The [local demo handoff](11-Demo-Handoff.md) includes startup and stop instructions, role access, the walkthrough, screenshots, evidence, and open gates. Chrome verified seeded approval and rejection notices, the masked reviewer correction screen, and the mock draft handoff. The sample ticket was released and the seed passed its count and coverage checks again. | Passed locally |

## UI redesign acceptance

| Check | Evidence |
| --- | --- |
| Role workspaces | Chrome inspected the existing layouts and verified the redesigned public access screens, customer overview and applications, reviewer worklist, support queue, staff management, and audit log. The responsive menu and the ticket's conversation and assistant shortcuts worked at 390 px. |
| Mobile customer journey | Chrome exercised registration, Mailpit email verification, sign-in, synthetic profile completion, credit card draft, three direct KYC uploads, application submission, and the customer notification. |
| Application and staff workflows | The isolated application and reviewer suites passed. They exercised KYC blocking and replacement, reviewer claim and step-up, linked support and a reviewed mock reply, approval and rejection history, notifications, and audit. |
| Assistant and data preservation | Chrome verified the labelled mock panel, separate reply and action views, and the editable draft handoff. Releasing the sample preserved the verified seed counts. |
| Build and source checks | The Docker image and Vite build succeeded. ESLint, 82 backend tests, five frontend tests, portal readiness, and the Gitleaks source scan passed. |

See the [guided demo](11-Demo-Handoff.md) and the [current homepage screenshot](../README.md).
