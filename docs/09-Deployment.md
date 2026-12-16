# Restricted AWS demo deployment

The application is deployed on one HTTPS origin in AWS Mumbai (`ap-south-1`) for invited evaluators. Both the hosted and local workspaces use fictional data.

## Hosted demo

The hosted workspace runs the SPA and API behind Nginx on EC2, with PostgreSQL and the worker services on a private container network. PostgreSQL and key material persist on encrypted EBS. Documents use private S3 quarantine and accepted buckets. Amazon SES delivers email to the approved sandbox inbox. The scheduled evaluation window ends **15 January 2027 at 11:00 p.m. IST**.

| Hosted check | Result |
| --- | --- |
| HTTPS and access | Trusted HTTPS, certificate renewal rehearsal, and a single evaluator prompt across sign-in, navigation, and refresh. |
| Roles and email | All four role sign-ins, staff MFA, AWS SES registration email, account verification, and subsequent sign-in passed. Other demo accounts use in-portal updates. |
| Customer and review | Browser upload, clean and blocked scanning, private reviewer download, application decision, status history, and in-app update passed. |
| Support and AI | Groq produced an editable draft and the agent sent a reviewed reply. An isolated AWS test simulated Groq quota failure and successfully called the free Gemini fallback. |
| Recovery | API restart preserved data. A PostgreSQL backup restored into an isolated database, and the isolated outbox test passed retries and recovery. |

The deployed address, evaluator credentials, role passwords, and staff authenticator keys are shared privately. If you received only the GitHub link, the [local walkthrough](11-Demo-Handoff.md) generates all four role logins and runs without cloud credentials. The deployed release line is maintained on `main`.

## Local release gate

| Check | Required evidence |
| --- | --- |
| Regression | Locked backend restore and tests, frontend build and tests, and the isolated portal acceptance suites. |
| Groq primary | Submit a fictional support ticket through the normal workflow and prepare a usable Groq draft. Check that Gemini was not called. |
| Gemini fallback | Simulate Groq HTTP 429 in the isolated test process, then accept one real Gemini response through the existing validator. |
| Privacy and failure | Exercise redaction failure, cancellation, denied access, bad responses, stale actions, and the manual workflow when both providers fail. |
| Quality | Record model versions, ready or partial results, and known limitations for representative cases. Use the complete golden set for the full evaluation gate. |

Use the [test commands](08-Testing-and-Evaluation.md#run-the-evaluation) and [evaluation reports](../evaluation/reports/README.md) for current evidence.

The local production-shaped stack passed HTTPS, the access gate, the ACME challenge path, SPA links, secure cookies, CSRF, and email verification with a local mail sink. Its steady memory use was about 2.0 GiB after startup. The [hosted checks](#hosted-demo) record the separate AWS acceptance results.

## AWS account checkpoint

AWS Skill Builder provides training access. Create an AWS resource account separately. Choose **Sign up for AWS (advanced)** if offered and select the **Free account plan**. Choose **Basic Support** if prompted. Complete the signup and wait for account activation. Open the AWS Management Console and check the **Cost and Usage** widget for your remaining credits and plan expiration. [AWS signup](https://signup.aws.amazon.com/billing/signup) · [AWS credit tracking](https://docs.aws.amazon.com/awsaccountbilling/latest/aboutv2/tracking-free-tier-usage.html)

Confirm the account is on the Free plan and record the remaining credits, expiry and evaluator access window privately. Verify service access and the projected credit burn in `ap-south-1`. Recalculate for the actual window, including EC2, gp3, public IPv4, S3, SES and any backup or transfer. The instance candidate is x86 Ubuntu on `m7i-flex.large` with 30 GB of encrypted gp3. Confirm practical memory headroom when ClamAV and Presidio run beside the portal and database. [AWS Free Tier FAQ](https://aws.amazon.com/free/free-tier-faqs/) · [EC2 Free Tier usage](https://docs.aws.amazon.com/AWSEC2/latest/UserGuide/ec2-free-tier-usage.html)

Verify AWS access via an authorized CLI session. The runbook requires a full restricted demo within the remaining Free plan credits, including time for verification and cleanup.

At indicative Mumbai list rates of about $0.10075 per compute-hour, $0.005 per IPv4 address-hour, and $0.0912 per gp3 GB-month, continuous use of the planned instance, IP and 30 GB volume accounts for about **$79 over 30 days** or **$39 over 15 days**. The estimate excludes S3, SES, backups, transfer and resources retained beyond the access window. Start with a 30-day evaluation window only if the account checks and remaining credit reserve support it. [Mumbai EC2 rate](https://skudex.io/compute/aws/m7i-flex.large) · [Mumbai gp3 rate](https://aws-pricing.com/ap-south-1.html) · [AWS IPv4 rate](https://aws.amazon.com/vpc/pricing/)

## Prepare the restricted release

Use the [AWS Compose file](../infrastructure/aws/compose.yml) with the existing app image build and database initialization. Keep the Docker data directory on encrypted EBS so the PostgreSQL volume and key material persist across restarts. The only published service is Nginx. Port 80 serves ACME challenges. On port 443, enter the evaluator credentials once to receive a protected browser cookie valid for seven days, then sign in to the portal with a role account. Use an EC2 role limited to the two S3 buckets and the verified SES sender. Require IMDSv2 with a response hop limit of 2 for SDK credential access from the API container. [EC2 metadata settings](https://docs.aws.amazon.com/AWSEC2/latest/UserGuide/configuring-instance-metadata-options.html)

Copy the [release environment template](../infrastructure/aws/portal.env.example) to `/etc/banking-portal/portal.env` with permissions `0600`. Fill it from verified account settings and private secrets. Preserve the signing and encryption keys after initial release. Create the configured certificate, evaluator, and ACME directories. Store hashed evaluator passwords as `evaluators.htpasswd`, readable by the Nginx worker, and send their individual credentials privately.

Use a certificate that matches the evaluator URL. For a public IP, Certbot 5.4 or later can request a short-lived certificate with `--preferred-profile shortlived --ip-address`. Obtain the first certificate before starting Nginx, then configure webroot renewal through the proxy and a deploy hook to refresh `fullchain.pem` and `privkey.pem` in the mounted directory and reload Nginx. Test renewal before distributing the URL. [Certbot IP certificates](https://letsencrypt.org/2026/03/11/shorter-certs-certbot)

From the reviewed repository checkout on EC2, seed the guided workspace using the temporary loopback-only overlay. It runs Mock and caps acceptance fixtures to the temporary Development listener. The storage credentials still come from the EC2 role.

```sh
export COMPOSE_PROJECT_NAME=banking-portal-demo-aws-guided
export COMPOSE_ENV_FILES=/etc/banking-portal/portal.env
export COMPOSE_FILE="$PWD/infrastructure/aws/compose.yml:$PWD/infrastructure/aws/compose.seed.yml"
docker compose up -d --build --wait --wait-timeout 180 api mailpit
node infrastructure/local/seed-demo.mjs "$COMPOSE_PROJECT_NAME" http://localhost:48380 http://localhost:48325 --mumbai-s3
docker compose stop api mailpit
export COMPOSE_FILE="$PWD/infrastructure/aws/compose.yml"
docker compose up -d --remove-orphans --wait --wait-timeout 180
```

Use `docker compose config --quiet` to validate the configuration without printing its resolved secrets.

## Deployment and acceptance

- Terminate HTTPS at the reverse proxy and serve the SPA and API under one origin. Keep PostgreSQL, ClamAV and Presidio on the instance's internal network. Restrict access to invited evaluators. Persist PostgreSQL and application key material on encrypted EBS.
- The existing storage API uses separate quarantine and private bucket names. Use private S3 buckets with Block Public Access, encryption, versioning for quarantine, a short quarantine lifecycle, and an origin-specific upload CORS policy. Verify that the browser's signed POST endpoint is also allowed by the portal's content security policy. The instance role should have access only to the required bucket operations.
- The hosted stack selects the SES API sender through the existing outbox. The SDK uses the EC2 role. Map each permitted portal alias to a unique verified sandbox inbox. Verify the approved sender and recipient identities in Mumbai, confirm the account's SES pricing plan, and check that a real message arrives. [SES sandbox](https://docs.aws.amazon.com/ses/latest/dg/request-production-access.html) · [SES pricing plans](https://aws.amazon.com/blogs/messaging-and-targeting/introducing-amazon-simple-email-service-ses-pricing-plans/)
- Deploy the reviewed commit, run the existing migration command, and seed the fictional workspace. Verify registration and email, clean and blocked document uploads, reviewer decisions, support and administrator workflows, MFA, and both live AI paths. Keep acceptance-only uploads and provider failure injection in isolated tests.
- Restart the stack, verify persisted data and outbox recovery, and prove a backup restores to an isolated database. Record the URL, commit, provider versions, resources, credit headroom, rollback procedure, and cleanup date. Account, provider and evaluator credentials belong in private stores.
