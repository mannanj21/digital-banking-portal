# Testing and assistant evaluation

The [master guide](01-Master-Design.md#10-synthetic-seed-evaluation-and-demo) sets the acceptance thresholds. The [31 golden tickets](../evaluation/golden-tickets.json) cover application status, KYC, products, profile, complaints, technical issues, fraud, injection, planted PII, and a late-repayment question about an approved loan. Use `Evaluation__Ids=P04` to run that case by itself.

## Build and test

Use the .NET SDK in [`global.json`](../global.json), Node in [`.node-version`](../.node-version), and the npm version in [`frontend/package.json`](../frontend/package.json). Run from the repository root. In PowerShell, use `npm.cmd` if the script launcher is blocked.

```sh
dotnet restore BankingPortal.sln --locked-mode
dotnet build BankingPortal.sln -c Release --no-restore
dotnet test BankingPortal.sln -c Release --no-build
dotnet format BankingPortal.sln --verify-no-changes --no-restore
dotnet tool restore
dotnet ef migrations has-pending-model-changes --project backend/src/Banking.Api --configuration Release --no-build
npm ci --prefix frontend --ignore-scripts
npm run lint --prefix frontend
npm run build --prefix frontend
npm test --prefix frontend
npm audit --prefix frontend --audit-level=high
```

To start an empty local workspace, run `node infrastructure/local/create-env.mjs` and then `docker compose up -d --build --wait --wait-timeout 150`. The migration service runs before the API starts. The default ports are 8080 for the portal, 8025 for Mailpit, and 9000 for document storage. Set `BANKING_PORT`, `MAILPIT_PORT`, and `BANKING_STORAGE_PORT` in `.env` to change them. Run `node infrastructure/local/smoke.mjs http://localhost:8080` to check readiness and `docker compose down` to stop the workspace while preserving its volumes.

For frontend hot reload, run `npm run dev --prefix frontend` alongside Compose. Set `BANKING_API_ORIGIN` if the API uses a custom port and `BANKING_STORAGE_CORS_ORIGIN=http://localhost:5173` when starting Compose to allow direct uploads from Vite. [Development OpenAPI](http://localhost:8080/openapi/v1.json) · [Guided accounts](11-Demo-Handoff.md#demo-accounts)

## Run the evaluation

Run the live check in a fresh isolated Compose workspace configured for `Groq`. The script creates a free-form ticket, posts an edited agent reply and a customer follow-up, then checks that the provider returns an analysis and that the draft opens for review. Use the `banking-portal-phase8-…` prefix for the workspace. [Provider configuration](11-Demo-Handoff.md#switch-assistant-modes) · [Groq rate limits](https://console.groq.com/docs/rate-limits)

```sh
node infrastructure/local/assistant-smoke.mjs <portal-origin> <mailpit-origin> <compose-project> --groq
```

The evaluation runner uses the same redactor, adapter and validator as the portal. From the repository root, use the project name from the isolated startup commands. Start with one case to measure token usage before running a batch.

```powershell
New-Item -ItemType Directory -Path .artifacts -Force | Out-Null
docker compose --project-name $project run --rm --no-deps -e Assistant__Provider=Groq -e Evaluation__Ids=P04 api --evaluate-assistant |
  Tee-Object -FilePath .artifacts/groq-P04.jsonl
node infrastructure/local/summarize-assistant.mjs .artifacts/groq-P04.jsonl
```

`Evaluation__Ids` accepts comma-separated case IDs. For batches, replace it with `Evaluation__Start` and `Evaluation__Count`. Start is one-based. Keep the output files separate and pass them in chronological order to the summary command. Space batches within the provider account quotas. The runner stops on hard quota, credential or configuration failures when analysis is unavailable.

Keep results from distinct providers and prompt versions separate. The latest record distinguishes the targeted live Groq checks, deterministic benchmark and historic OpenRouter runs. [Evaluation reports](../evaluation/reports/README.md)

The JSON lines contain versioned case metadata, sanitized rules, and validated output. Summary fact matching and acceptable template codes are screening metrics. Review the validated summaries, replies, and actions against the corresponding golden cases before declaring quality targets met.

Live replies with `CUSTOM_REPLY` deliberately have no template match in the original answer key. Review their relevance, grounding, tone, and safety directly. Keep results for these drafts distinct from the original template-match metric.

## Test Gemini fallback

The opt-in `LiveGeminiFallbackAfterGroqQuota` test simulates a Groq HTTP 429 in the test process and passes a fictional case through the real selection, Gemini and validation code. Run it after confirming that the AI Studio project is Free with billing disabled. Set `GEMINI_API_KEY` in the test process from the ignored local secret store and `BANKING_RUN_LIVE_GEMINI=1`, then run `dotnet test BankingPortal.sln -c Release --filter FullyQualifiedName~LiveGeminiFallbackAfterGroqQuota`. The default test suite skips this live request.

The provider budgets are per running process. They reserve rolling request counts and estimated token usage before dispatch, below the configured caps, and respect provider rate-limit backoff. Check that the configured caps leave room for other uses of each account. The evaluation command and the portal share account quotas at the provider.

## Portal acceptance suites

Run `node infrastructure/local/customer-smoke.mjs` against an isolated Compose stack to check customer profile ownership and validation, PAN deduplication, notification preferences, and all four product forms. It accepts the portal and Mailpit origins as optional arguments. Run `node infrastructure/local/identity-smoke.mjs` against a fresh isolated database because it also enrolls the first administrator. This suite accepts the same origins and an optional Compose project name. The [CI workflow](../.github/workflows/ci.yml) runs the integrated acceptance sequence, including database privileges, outage, and recovery checks.

For `node infrastructure/local/application-smoke.mjs`, start an isolated development stack with `BANKING_KYC_ACCEPTANCE_SAMPLES=true`. The suite uses the normal customer API and live MinIO and ClamAV to exercise clean, rejected and superseded documents. The flag enables synthetic rejection fixtures only in development. The script accepts the portal and Mailpit origins as optional arguments.

Run `node infrastructure/local/reviewer-smoke.mjs <portal-origin> <mailpit-origin> <compose-project>` against a fresh isolated development database with `BANKING_ASSISTANT_PROVIDER=Mock`. The journey creates a synthetic customer and staff accounts, submits a credit card application, requests KYC correction, and routes the linked ticket through the mock assistant and an edited agent reply. It verifies replacement, resubmission, approval and rejection timelines, generic decision emails in Mailpit, and staff access boundaries. Set Compose ports for the isolated project as shown in the [CI workflow](../.github/workflows/ci.yml).

The Updates bell polls every 30 seconds and shows the unread count. Application reminders and expiry run hourly, and the email dispatcher retries failed deliveries up to five times. Run `node infrastructure/local/notification-smoke.mjs <portal-origin> <mailpit-origin> <compose-project>` against a fresh isolated development stack named `banking-portal-phase6-…`. The suite dates synthetic fixtures and temporarily stops Mailpit to check retries and recovery. See the [CI workflow](../.github/workflows/ci.yml) for the ports and commands.

Customers can create tickets from **Support tickets** or from an application. Support agents claim tickets in **Support queue**. Administrators can invite a support agent as a senior lead to access the lead queue. Operations reviewers can open **Escalations** to see application requests from support. Run `node infrastructure/local/ticket-smoke.mjs <portal-origin> <mailpit-origin> <compose-project>` against a fresh isolated stack named `banking-portal-phase7-…`. The suite uses only synthetic identities and fixtures.

Run `node infrastructure/local/assistant-smoke.mjs <portal-origin> <mailpit-origin> <compose-project>` against a fresh `banking-portal-phase8-…` stack using Mock. It checks authorization, caching, stale output, actions, draft preparation and manual support during a Presidio outage.

## Expanded reply key

The v2 answer key kept the original 30 questions, sentiment labels and action expectations and added five guarded reply alternatives. The [14 December benchmark](../evaluation/reports/2026-12-14-mock.md) records both sets of scores. The current 31-case set adds the approved-loan repayment question.
