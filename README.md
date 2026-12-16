# Digital Banking Portal & AI Support Assistant

A banking application and support demo for four roles. Customers apply for savings accounts, fixed deposits, credit cards and personal loans. Operations reviewers verify documents and make decisions. Support agents manage tickets with an assistant that drafts replies for review. Administrators invite staff and manage access.

Use fictional identities and the supplied practice documents. The portal does not open or service real accounts, issue credit, or move money. Live assistant mode sends masked case context to the selected external provider.

![Portal homepage with the product entry point, application guide and frequently asked questions](docs/screenshots/portal-home.png)

## Run locally

Install Docker with Compose v2 and use the Node.js version in [`.node-version`](.node-version). Run these from the repository root.

```sh
node infrastructure/local/create-env.mjs
docker compose up -d --build --wait --wait-timeout 150
```

Open the [portal](http://localhost:8080) and the [local email inbox](http://localhost:8025). Register with a fictional name and a `.test` address, then verify it through the inbox. Choose **Profile → Use training profile**, open a product, create a draft, and upload its practice documents. Submit when the file checks pass. Use **My applications** for progress and **Updates** for notices.

For all four roles, use the [guided walkthrough](docs/11-Demo-Handoff.md#create-a-fresh-guided-demo). It creates accounts and example cases in a separate Compose project. From there, try the [five end-to-end assistant scenarios](docs/12-Assistant-Scenarios.md), including missing documents, correction and resubmission, exhausted attempts, and questions about approved loan terms.

The default local provider is **Mock**, which runs without an API key. In live mode, **Groq** uses `openai/gpt-oss-20b` with Zero Data Retention. The optional **Gemini** fallback uses `gemini-3.1-flash-lite` on a Free project with billing disabled. Both paths are restricted to masked fictional demo data. If live analysis is unavailable, agents can continue in the normal reply composer. [Provider setup](docs/11-Demo-Handoff.md#switch-assistant-modes)

Compose binds the portal, local inbox and direct upload endpoint to loopback. To change ports, set `BANKING_PORT`, `MAILPIT_PORT` and `BANKING_STORAGE_PORT` in `.env`. The first build may take several minutes while Docker builds MinIO and pulls ClamAV and Presidio. Keep `.env` with the database, Data Protection and storage volumes. The setup script can add missing settings without replacing existing values. To stop the default workspace and preserve its volumes, run `docker compose down`.

## How it works

| Workspace | Main workflow |
| --- | --- |
| Customer | Apply, upload files, respond to requested corrections, and contact support from an application. |
| Operations reviewer | Claim applications, verify documents, request corrections, and record a decision. |
| Support agent | Claim tickets, check linked application facts, draft replies, and refer eligible cases. |
| Administrator | Invite staff, deactivate access, reset staff MFA, and review the audit log. |

React 19 and TypeScript provide the frontend. The ASP.NET Core 10 API serves the SPA and API on the same origin in Compose. EF Core applies migrations to PostgreSQL. MinIO holds quarantined and accepted uploads, and ClamAV scans uploads before review. Mailpit captures local email. Presidio and portal recognizers mask sensitive text before live inference. The assistant validates returned drafts and actions against the current case and agent permissions. The agent reviews replies and confirms workflow changes.

## Develop and verify

For host-side builds, install the .NET SDK in [`global.json`](global.json) and the npm version in [`frontend/package.json`](frontend/package.json).
In Windows PowerShell, use `npm.cmd` if local policy blocks the `npm.ps1` launcher.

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
node infrastructure/local/smoke.mjs http://localhost:8080
```

Run `npm run dev --prefix frontend` alongside Compose for hot reload. Set `BANKING_API_ORIGIN` if the API uses a custom port. For direct uploads from Vite, set `BANKING_STORAGE_CORS_ORIGIN=http://localhost:5173` when starting Compose. Use [readiness](http://localhost:8080/api/v1/health), [liveness](http://localhost:8080/api/v1/health/live), and the [development OpenAPI document](http://localhost:8080/openapi/v1.json) to inspect the local service.

On an empty development database, [bootstrap the first administrator](docs/11-Demo-Handoff.md#bootstrap-an-administrator-on-an-empty-database) or use the guided seed. The Compose `migrate` service applies database migrations before the API starts. See the [acceptance suites](docs/08-Testing-and-Evaluation.md#portal-acceptance-suites) and [CI workflow](.github/workflows/ci.yml) for isolated integration checks.

## Project documentation

| Topic | Document |
| --- | --- |
| Run the full local demo, find practice files and switch providers | [Guided walkthrough](docs/11-Demo-Handoff.md) |
| Reproduce realistic support cases | [Assistant scenarios](docs/12-Assistant-Scenarios.md) |
| Understand what the assistant receives and what it can suggest | [Assistant pipeline](docs/05-AI-Assistant.md) |
| Run tests and interpret the results | [Testing and evaluation](docs/08-Testing-and-Evaluation.md) · [Evaluation reports](evaluation/reports/README.md) |
| Review requirements, controls and technical decisions | [Master design](docs/01-Master-Design.md) · [Security design](docs/04-Security-Design.md) · [Decision log](docs/10-Decision-Log.md) |
| Check progress and open acceptance gates | [Implementation plan](docs/07-Implementation-Plan.md) |
| Prepare and verify the AWS demo | [Deployment checklist](docs/09-Deployment.md) |

The release build passed 175 backend tests, five frontend tests, formatting, lint, and migration consistency. The local portal and targeted live Groq cases have also been verified. Full live-model evaluation, broader common and breached-password screening, hosted email verification and AWS deployment remain open. Free model quotas can interrupt live analysis.
