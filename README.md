# Digital Banking Portal & AI Support Assistant

A full-stack ASP.NET Core and React assessment project. A customer can apply for a product, submit KYC documents, and track the review. Staff review applications and respond to support tickets with help from an AI assistant.

![Banking portal homepage with the customer guide and product entry points](docs/screenshots/portal-home.png)

## Watch the live walkthrough

This 2-minute, 22-second recording follows a personal loan application on the AWS demo. Operations verifies two documents and requests replacements for two others. A customer disputes a rejection, and a support agent uses live AI to review the summary, negative sentiment, suggested reply, and next steps. The agent edits and sends the reply, the customer resubmits the documents, and Operations approves the application before support closes the ticket.

https://github.com/user-attachments/assets/cb72cbc4-b70a-4b6e-8b47-4f1b259e477a

## Assessment coverage

| What the assessment asks for | Where to see it |
| --- | --- |
| **Register and create a profile** | Create a `.test` account, verify it in the local email inbox, then complete **Profile** with training details. |
| **Apply for banking products** | Open **Products** to start a savings account, fixed deposit, credit card, or personal loan application. |
| **Upload KYC documents** | Choose a practice file in the application. The portal uploads it to private quarantine and scans it with ClamAV before a reviewer can verify it. |
| **Track application status** | Open **My applications** for the current stage, status history, and any requested corrections. |
| **Receive approval or rejection notifications** | A reviewer records a decision. The customer sees it in **Updates** and can receive an email. The local inbox shows delivery. |
| **AI ticket summarization and sentiment** | Claim a ticket as the support agent and select **Assistant → Analyze ticket**. **Case brief** shows the summary, sentiment, and context for the next step. |
| **Suggested replies and next-best actions** | **Replies** opens an editable draft. **Actions** shows suggestions allowed for the current case. The agent reviews replies and confirms any workflow changes. |

## Run the demo locally

Use fictional data and the supplied practice documents. The AWS portal is restricted to invited evaluators. The local demo runs without a cloud account or an AI API key.

Install Docker with Compose v2 and the Node.js version in [`.node-version`](.node-version). With Docker running, run this command from the repository root.

```sh
node infrastructure/local/start-guided-demo.mjs
```

Open the [portal](http://localhost:48380) or [test inbox](http://localhost:48325). The first run may take several minutes. It creates four role accounts, a credit card correction case, a rejected fixed deposit, and a savings draft.

| Role | Sign-in email |
| --- | --- |
| Customer | `customer-01@demo.banking.test` |
| Operations reviewer | `reviewer-one@demo.banking.test` |
| Support agent | `agent-one@demo.banking.test` |
| Administrator | `admin@demo.banking.test` |

The setup writes all four passwords and the staff authenticator setup keys to the Git-ignored `.artifacts/demo/banking-portal-demo-evaluator-guided/accounts.json`. Add each staff key as a time-based entry in an authenticator app, then use its six-digit code at sign-in. Use separate browser profiles to keep role sessions apart.

As the customer, open the credit card application and choose **Get support for this application**. Ask whether you need to upload address proof, resubmit, or wait for review. As the agent, claim the ticket and analyze it. Then follow the reviewer and customer steps in the [guided walkthrough](docs/11-Demo-Handoff.md).

## Stack and deployment

ASP.NET Core 10 serves the React and TypeScript UI and API on one origin. EF Core and PostgreSQL store applications, tickets, status history, and audit events. The local demo uses MinIO, Mailpit, and the offline assistant. AWS Mumbai uses EC2, Nginx HTTPS, encrypted EBS, private S3, and Amazon SES. In live mode, Presidio masks sensitive context before Groq analysis, with Gemini available as a fallback.

`main` is the deployed release line. [`local-demo`](https://github.com/mannanj21/digital-banking-portal/tree/local-demo) preserves the standalone local baseline. The one-command local walkthrough also runs from `main`.

## Project documentation

- [Guided walkthrough, role tasks, and practice documents](docs/11-Demo-Handoff.md)
- [Five realistic assistant scenarios](docs/12-Assistant-Scenarios.md)
- [Architecture](docs/01-Master-Design.md) · [Security](docs/04-Security-Design.md) · [Assistant](docs/05-AI-Assistant.md)
- [Development and tests](docs/08-Testing-and-Evaluation.md#build-and-test) · [AWS deployment and hosted checks](docs/09-Deployment.md)
