# Guided banking walkthrough

The guided demo gives you one account for each role and three applications at different stages. [Create a fresh demo](#create-a-fresh-guided-demo) after a new clone. [Restart an existing demo](#restart-the-existing-demo) to keep its current data. Run commands from the repository root in PowerShell with Docker Desktop running.

## Restart the existing demo

Use this block if you already seeded the `banking-portal-demo-local-guided` workspace. It starts live Groq mode with the saved accounts, applications and tickets. Use `Mock` on the provider line if you want to run without a live key.

```powershell
$env:BANKING_PORT = '48280'
$env:MAILPIT_PORT = '48225'
$env:BANKING_STORAGE_PORT = '48200'
$env:BANKING_KYC_ACCEPTANCE_SAMPLES = 'true'
$env:BANKING_ASSISTANT_PROVIDER = 'Groq'
$project = 'banking-portal-demo-local-guided'

docker compose --project-name $project up -d --build --wait --wait-timeout 150
```

The portal runs on port 48280 and the test email inbox runs on port 48225. Use separate browser profiles to switch between roles. Find passwords and staff authenticator setup keys in the Git-ignored `.artifacts/demo/banking-portal-demo-local-guided/accounts.json` file. [Banking portal](http://localhost:48280) · [Test email inbox](http://localhost:48225)

## Create a fresh guided demo

The fresh demo uses its own database and ports. The seeder prepares the cases in Mock mode, which works without a provider key. After it succeeds, you can switch to live analysis.

```powershell
node infrastructure/local/create-env.mjs
if ($LASTEXITCODE -ne 0) { throw 'Local configuration setup failed.' }

$env:BANKING_PORT = '48380'
$env:MAILPIT_PORT = '48325'
$env:BANKING_STORAGE_PORT = '48300'
$env:BANKING_KYC_ACCEPTANCE_SAMPLES = 'true'
$env:BANKING_ASSISTANT_PROVIDER = 'Mock'
$project = 'banking-portal-demo-fresh-guided'

docker compose --project-name $project up -d --build --wait --wait-timeout 150
if ($LASTEXITCODE -ne 0) { throw 'The guided demo did not start.' }

node infrastructure/local/seed-demo.mjs $project http://localhost:48380 http://localhost:48325
```

The fresh demo uses port 48380 for the portal and port 48325 for the inbox. Its credentials are stored in `.artifacts/demo/banking-portal-demo-fresh-guided/accounts.json`. [Fresh banking portal](http://localhost:48380) · [Fresh test email inbox](http://localhost:48325)

## Switch assistant modes

Run this in the same PowerShell session as the startup block for your chosen project. Set the provider to `Groq` for live analysis, or use `Mock` for offline testing. Compose recreates the API container with the updated setting and reuses the project's data.

```powershell
$env:BANKING_ASSISTANT_PROVIDER = 'Groq'
docker compose --project-name $project up -d --no-deps --wait api
```

For Groq, use a free account and enable Zero Data Retention. Set `GROQ_API_KEY` and `GROQ_ZERO_DATA_RETENTION=true` in the ignored `.env`. To enable the Gemini fallback, add `GEMINI_API_KEY`, `GEMINI_ENABLED=true`, and `GEMINI_FREE_PROJECT=true` after verifying in AI Studio that the key belongs to a Free project with billing disabled. Use fictional details throughout. If neither provider can return usable analysis, the agent can still reply manually. [Assistant setup and testing](08-Testing-and-Evaluation.md#run-the-evaluation)

## Demo accounts

| Role | Sign-in name (add `@demo.banking.test`) | First task |
| --- | --- | --- |
| Customer | customer-01 | Open My applications. The credit card needs a document correction, the fixed deposit has a recorded decision, and the savings application is a draft. |
| Reviewer | reviewer-one | Open the assigned credit card in Review queue. Verify documents, request corrections and record the final decision. |
| Support agent with senior permissions | agent-one | Claim a ticket by reference. Read Conversation, use Assistant to prepare a reply, and check the linked application in Case details. |
| Administrator | admin | Invite staff, manage access and inspect the audit log. |

## Manage staff

Open **Staff** and use **Unlock staff actions**. Enter your current password and a fresh six-digit authenticator code. Confirmation lasts ten minutes.

- **Invite staff** assigns the role and team. Open the invitation for the test address in the local inbox. The invitee has 48 hours to open the link, then sets a password and enrolls an authenticator.
- **Reset MFA** signs an active staff member out and requires a new authenticator at their next sign-in.
- **Deactivate** blocks sign-in and returns assigned work to the queue. The account and audit history stay available. Use **Cancel invitation** while an invitation is pending.
- **Audit log** shows the recorded staff actions and their timestamps.

## Bootstrap an administrator on an empty database

The guided seed already creates the administrator. For an empty development workspace, start Compose, then run this block. Use a fictional address and a private password of at least 12 characters. The first sign-in prompts for authenticator setup.

```powershell
$env:Admin__Email = 'admin@banking.test'
$env:Admin__Password = [System.Net.NetworkCredential]::new('', (Read-Host 'Bootstrap administrator password' -AsSecureString)).Password
try {
    docker compose run --rm --no-deps -e Admin__Email -e Admin__Password api --seed-admin
} finally {
    Remove-Item Env:Admin__Password, Env:Admin__Email
}
```

## Follow one application

Open the credit card as the customer. Use **Get support for this application** to carry the application reference into a new ticket. Describe the issue in your own words using fictional details, or choose **Address proof and application review** to prefill a scenario. As the agent, claim the ticket, select **Assistant → Analyze ticket**, then open **Replies → Edit in reply composer**. The customer sees the reply after the agent sends it. [Complete application scenario](12-Assistant-Scenarios.md)

## Practice documents

Download the files below or select the same filename directly in the application. The uploader recognizes the original file contents. The reviewer can mark the first address copy unreadable and request the clearer replacement.

| Use | Files |
| --- | --- |
| Identity and income | [Identity proof](../frontend/public/demo-documents/identity-proof.pdf) · [Income proof](../frontend/public/demo-documents/income-proof.pdf) |
| Address correction | [Original address proof](../frontend/public/demo-documents/address-original.pdf) · [Replacement](../frontend/public/demo-documents/address-replacement.pdf) |
| Bank statement or photograph | [Statement](../frontend/public/demo-documents/account-statement.pdf) · [Photo placeholder](../frontend/public/demo-documents/fictional-photo.png) |
| Failed file check | [Unreadable fixture](../frontend/public/demo-documents/unreadable-file.pdf) has an intentionally invalid PDF header. Select it in a development workspace with acceptance files enabled. |

## Verification email

Mailpit captures local verification, password reset, invitation and update emails. Use the inbox port from your startup block. Staff and customers who are already verified can sign in without opening it. Authenticated SMTP is implemented for verified senders and privately mapped test recipients. Hosted delivery verification remains open. [SMTP configuration and recipient controls](04-Security-Design.md#notifications-and-scheduled-processing)

Stop the guided workspace with `docker compose --project-name $project stop`. This preserves its data. For development commands and automated tests, see the [README](../README.md).
