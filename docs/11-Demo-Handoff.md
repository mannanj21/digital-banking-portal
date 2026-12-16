# Guided banking walkthrough

The guided demo gives you one account for each role and three applications at different stages. Install Docker with Compose v2 and the Node.js version in [`.node-version`](../.node-version), then run commands from the repository root. [Create a fresh demo](#create-a-fresh-guided-demo) after cloning. [Restart an existing demo](#restart-the-existing-demo) to keep its data.

## Create a fresh guided demo

```sh
node infrastructure/local/start-guided-demo.mjs
```

This starts the local portal, Mailpit, PostgreSQL, MinIO, ClamAV, and Presidio, then seeds the accounts and three applications. The offline assistant works without an AI key. The script uses ports 48380 for the portal, 48325 for the test inbox, and 48300 for document storage. Start Docker first and make sure those ports are available. [Banking portal](http://localhost:48380) · [Test email inbox](http://localhost:48325)

The setup creates a different password for every account and stores all passwords and staff authenticator keys in the Git-ignored `.artifacts/demo/banking-portal-demo-evaluator-guided/accounts.json`. For staff sign-in, add the entry's `authenticator` key to an authenticator app as a time-based account. Use the resulting six-digit code after entering the password. The setup key itself is only used when adding the entry. A code works once, so wait for the next one if you have already used it.

## Restart the existing demo

Run the same startup command again to reopen the evaluator workspace and preserve its data. To stop it, run `docker compose --project-name banking-portal-demo-evaluator-guided stop`.

Use the following PowerShell block if you already seeded the older `banking-portal-demo-local-guided` workspace on port 48280 and want to keep using it. This starts without an AI key.

```powershell
$env:BANKING_PORT = '48280'
$env:MAILPIT_PORT = '48225'
$env:BANKING_STORAGE_PORT = '48200'
$env:BANKING_KYC_ACCEPTANCE_SAMPLES = 'true'
$env:BANKING_ASSISTANT_PROVIDER = 'Mock'
$project = 'banking-portal-demo-local-guided'

docker compose --project-name $project up -d --build --wait --wait-timeout 150
```

The portal runs on port 48280 and the test email inbox runs on port 48225. Use separate browser profiles to switch between roles. Find passwords and staff authenticator setup keys in the Git-ignored `.artifacts/demo/banking-portal-demo-local-guided/accounts.json` file. [Banking portal](http://localhost:48280) · [Test email inbox](http://localhost:48225)

## Switch assistant modes

After seeding and adding your own provider configuration, use this PowerShell block for the evaluator workspace. Set the provider to `Groq` for live analysis or `Mock` for offline use. Compose recreates the API container and reuses the project's data. If you normally use the older workspace, use its project name and port settings from the previous section.

```powershell
$env:BANKING_PORT = '48380'
$env:MAILPIT_PORT = '48325'
$env:BANKING_STORAGE_PORT = '48300'
$env:BANKING_KYC_ACCEPTANCE_SAMPLES = 'true'
$env:BANKING_ASSISTANT_PROVIDER = 'Groq'
docker compose --project-name banking-portal-demo-evaluator-guided up -d --no-deps --wait api
```

For Groq, use a free account and enable Zero Data Retention. Set `GROQ_API_KEY` and `GROQ_ZERO_DATA_RETENTION=true` in the ignored `.env`. To enable the Gemini fallback, add `GEMINI_API_KEY`, `GEMINI_ENABLED=true`, and `GEMINI_FREE_PROJECT=true` after verifying in AI Studio that the key belongs to a Free project with billing disabled. Use fictional details throughout. If neither provider can return usable analysis, the agent can still reply manually. [Assistant setup and testing](08-Testing-and-Evaluation.md#run-the-evaluation)

## Demo accounts

| Role | Sign-in email | First task |
| --- | --- | --- |
| Customer | `customer-01@demo.banking.test` | Open **My applications**. The credit card needs a document correction, the fixed deposit has a recorded decision, and the savings application is a draft. |
| Reviewer | `reviewer-one@demo.banking.test` | Open the assigned credit card in **Review queue**. Verify documents, request corrections and record the final decision. |
| Support agent with senior permissions | `agent-one@demo.banking.test` | Claim a ticket by reference. Read **Conversation**, use **Assistant** to prepare a reply, and check the linked application in **Case details**. |
| Administrator | `admin@demo.banking.test` | Invite staff, manage access and inspect the audit log. |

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

1. As the customer, open the credit card marked **Information requested**. Choose **Get support for this application** and ask whether you need to replace the address proof, resubmit, or wait.
2. As the agent, claim the ticket and select **Assistant → Analyze ticket**. Read the case brief and sentiment, review any suggested actions, and open a suggested reply in the composer. Edit and send it.
3. As the customer, upload `address-replacement.pdf`, wait for **Scan passed**, and select **Resubmit application**. The status changes to **Under review**.
4. As the reviewer, open the application, verify the replacement, and record the decision. As the customer, check the status history and **Updates**. Locally, Mailpit captures the corresponding decision email.

For registration and profile setup, sign out of the customer workspace, create a new `.test` account, open its verification link in the inbox, and choose **Profile → Use training profile** after signing in. [More application and support scenarios](12-Assistant-Scenarios.md)

## Practice documents

Download the files below or select the same filename directly in the application. The uploader recognizes the original file contents. The reviewer can mark the first address copy unreadable and request the clearer replacement.

| Use | Files |
| --- | --- |
| Identity and income | [Identity proof](../frontend/public/demo-documents/identity-proof.pdf) · [Income proof](../frontend/public/demo-documents/income-proof.pdf) |
| Address correction | [Original address proof](../frontend/public/demo-documents/address-original.pdf) · [Replacement](../frontend/public/demo-documents/address-replacement.pdf) |
| Bank statement or photograph | [Statement](../frontend/public/demo-documents/account-statement.pdf) · [Photo placeholder](../frontend/public/demo-documents/fictional-photo.png) |
| Failed file check | [Unreadable fixture](../frontend/public/demo-documents/unreadable-file.pdf) has an intentionally invalid PDF header. Select it in a development workspace with acceptance files enabled. |

## Verification email

Mailpit captures local verification, password reset, invitation and update emails. Staff and customers who are already verified can sign in directly. The hosted demo uses Amazon SES and passed registration, email verification, and subsequent sign-in with an approved sandbox inbox. Other hosted demo accounts use in-portal updates. [AWS verification and delivery scope](09-Deployment.md#hosted-demo)
