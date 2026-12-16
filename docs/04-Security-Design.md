# Identity and security configuration

The [master guide](01-Master-Design.md#6-security-specification) defines the security requirements. This document records the local implementation and configuration.

| Control | Implementation |
| --- | --- |
| Demo accounts | Local addresses end in `.test`. Public registration creates only a Customer role and records purpose `BANKING_DEMO` and consent version `1.0`. Staff creation uses an Admin invitation and 48-hour single-use token. |
| Passwords | ASP.NET Core Identity hashes passwords. The portal enforces 12–128 characters and blocks common password patterns. Five failed attempts lock the account for 15 minutes. |
| Session | Access JWT lifetime is at most 10 minutes. Opaque refresh credentials are 256 bits and stored by hash. Rotation is transactional and detected reuse revokes the family. Absolute limits are 7 days for customers and 12 hours for staff. Idle limits are 30 and 15 minutes respectively. The API checks the current user and family for each authenticated request. |
| Browser security | Same-origin API. `__Host-` cookies use HttpOnly, Secure, SameSite Strict and path `/`. Unsafe API requests require the `X-CSRF-Token` header. The development-only loopback listener supports browsers that treat `localhost` as secure. Deployed access requires HTTPS and an outer evaluator access gate. |
| MFA | Staff must enroll before they receive an access token. Customers can enable or disable MFA after step-up. Authenticator secrets are protected using Data Protection. Recovery codes are one-time, high-entropy and stored by hash. TOTP verification rejects replayed codes within the acceptance window. |
| Step-up | A successful password check and TOTP when enrolled authorize sensitive operations within the existing session for 10 minutes. |
| Audit | Identity mutations and audit appends share a transaction. The runtime database role can append and read audit rows. Administrator views omit restricted network metadata and chain internals. The verifier checks row order and hashes at startup and daily thereafter. |
| Email | The security outbox protects recipient and message payload until delivery, then clears the payload. Mailpit listens on localhost. Links carry single-use tokens in fragments. The dispatcher leases events and retries failed delivery. SMTP delivery is at least once, with a stable message ID on retries. |
| Throttling | Per-IP one-minute buckets. General API 180, login 20, password and session operations 24, registration 6, recovery 10 and MFA 18. Account lockout operates separately. |

## Local configuration

- The environment generator preserves existing database passwords and adds a JWT signing key when upgrading a foundation-only `.env`.
- Preserve the private Data Protection volume and signing key across restarts. Restore the key volume with its database. Protect the volumes and secrets as part of deployment.
- Use the environment-only `--seed-admin` command to create the first Admin. Synthetic plaintext credentials and recovery codes are shown to the account holder during the relevant setup flow. The portal stores password and recovery-code hashes.
- `Portal__Origin` determines security email links. Compose selects the configured localhost port. An external installation must use an approved HTTPS origin, protected secrets, and an authorized delivery configuration.

## Customer profile protection

- Profile routes require the Customer role and use the authenticated customer ID for every read and write. Identity owns the verified email. Profile writes update the Identity display name in the same transaction.
- PAN uses AES-256-GCM with a fresh nonce, authentication tag, key ID and customer-specific associated data. A separate HMAC-SHA256 key and unique index detect duplicates. API responses carry only the masked PAN. Optional Aadhaar data is limited to four digits.
- Local configuration holds the active encryption key ID, its key material and the separate deduplication key. For encryption-key rotation, keep previous keys available by ID, switch new writes to the new ID and re-encrypt older rows before retiring their key. Plan a coordinated rehash for deduplication-key rotation so uniqueness remains enforced. Protect and back up both sets of keys independently of the database.
- Runtime credentials have SELECT, INSERT and UPDATE for customer profiles and SELECT for the product catalogue. Profile and preference mutations record audit action and customer ID without copying submitted fields into audit metadata.

## Application and KYC boundaries

- Application writes require the owner, the expected row version and a valid state. Command receipts make retries idempotent. PostgreSQL enforces one active application per customer and product. Status history, protected snapshots and audit records are append-only for the runtime role.
- Submission validates the stored product form, checks profile completeness and age using the India business date, and requires every mandatory current document to be clean. The submission snapshot is protected using an application-specific Data Protection purpose and carries the existing AES-GCM PAN ciphertext. The income shortfall is a reviewer-side flag.
- The portal issues five-minute presigned POSTs for approved fictional files. The policy requires the generated key, declared MIME type, and exact byte count within 5 MiB. An upload grant carries write permission for one quarantine key. The configured storage origin is scoped separately from the API origin.
- Completion verifies size and content type and records the exact immutable quarantine version. The background job reads that version, validates the approved sample hash, runs live ClamAV, and parses the PDF or image before promoting those same bytes to the private SSE-S3 bucket. Active PDF actions and embedded payloads are rejected. Exact quarantine versions are removed after finalization, with a one-day bucket lifecycle for leftovers.
- A transaction coordinates scan status, notices, history and audit. Scanner or storage failures retry up to three attempts before blocking the document. Document replacement and removal preserve history and the per-type attempt count. Customer-facing document routes serve metadata and upload grants.
- **Scan passed** confirms that the approved file passed these technical checks. The assigned reviewer checks whether the document meets the application requirements. The scanner stores the original approved bytes, including any text or metadata in them. The assistant receives document types and statuses.

## Reviewer access

- The OpsReviewer queue exposes claim metadata. Application details require assignment and read the latest protected submission snapshot. Release and deactivation remove access to active reviews. Other staff roles cannot use the reviewer API.
- A full PAN reveal requires a current assignment, an active review and recent step-up in the current session. The response and audit event share a transaction boundary. The audit records the actor, application and correlation ID. The browser masks the displayed PAN again after 60 seconds.
- Only an active assigned reviewer can request a short-lived file URL for a promoted document. The API commits the access audit before returning the 60-second signed GET. The signed response specifies the scanned MIME type and an attachment filename. The private bucket policy grants the service access to promoted objects.
- A correction request grants edits to specific product fields and document types. The next protected snapshot copies only the requested profile values. Reviewer notes stay within assigned review detail, while customers receive the approved rejection label and a generic email nudge.

## Notifications and scheduled processing

- Notifications and unread counts are scoped to the authenticated owner. Read actions require CSRF validation and can be repeated safely.
- Optional email payloads are protected until delivery. The dispatcher checks the customer's current email preference and uses the verified address. Security mail is independent of that preference.
- Delivery reuses a stable Message-ID, allows five attempts, and clears payloads after delivery or terminal failure. SMTP delivery is at least once if a worker stops after the server accepts the message but before it records the receipt.
- The application deadline worker uses the same transaction lock as interactive writes. Expiry writes state, history, audit and an in-app notice together. A narrowly granted database function removes processed outbox rows after 30 days.

Mailpit is the local email sink. For external SMTP, configure `BANKING_SMTP_HOST`, `BANKING_SMTP_PORT`, `BANKING_SMTP_TLS=true`, a verified `BANKING_SMTP_FROM`, and provider credentials in the private environment. Map each permitted test identity to its own verified inbox in `BANKING_SMTP_RECIPIENTS`, a JSON object keyed by the complete portal email. An external host requires TLS and a unique mapped address. Unmapped identities cannot send externally. Seed the local fixtures before switching transports. After applying the settings, the local Mailpit service can be omitted with `docker compose up -d --scale mailpit=0`. Verify delivery to a controlled inbox as part of hosted acceptance.

The AWS demo uses the SES API with the EC2 role and a private recipient mapping. Registration email, verification, and sign-in passed using the approved sandbox inbox. The HTTPS evaluator gate issues a seven-day Secure, HttpOnly cookie. Portal authorization and staff MFA apply after entry. [Hosted verification](09-Deployment.md#hosted-demo)

## Support tickets and escalations

- Customer queries filter by ticket owner and exclude internal notes before serialization. Agent details require assignment. Senior tickets require an active lead, including after claim. The shared write transaction protects assignment, row versions, idempotency and the per-customer limit.
- Unassigned agent queues omit the subject, sender and message text. Linked application summaries include product, status, dates, rejection code and document status. They omit form contents, customer identifiers, filenames and download URLs.
- Reviewer escalations expose the application and ticket references and a coded reason. Application assignment is required to resolve them. Compliance flags route to active senior support, and each open escalation is deduplicated.
- Ticket messages and status history allow append and read for the runtime role. Delivery emails contain a ticket reference and a portal link. Free text, internal notes and customer identifiers stay out of notifications, audit metadata and logs.
- The assistant redacts public conversation text before model generation. Known values and banking patterns are matched on the same normalized text. Overlapping matches are masked together so a known suffix cannot split a longer identifier. These masks apply to assistant input. The original message remains available in the authorized ticket conversation.

The [implementation progress](07-Implementation-Plan.md) records local acceptance results and the remaining phases.

## Phase 10.3 ASVS self-check

This is a local review of the Level 1 controls in scope for the synthetic portal and selected Level 2 authentication and file controls in the master guide. Evidence below comes from the implementation and its isolated Compose tests. Hosted controls need separate verification. [OWASP ASVS 5.0.0](https://asvs.owasp.org/downloads/)

| ASVS area | Local evidence and result |
| --- | --- |
| V1–V4 encoding, business rules, browser and API | Named DTOs and server-owned field schemas bound inputs. Source review found fixed SQL statements and React text rendering. `smoke.mjs` covers CSP, frame ancestors, referrer and MIME policies, generic error responses and correlation IDs. Identity and application smoke tests cover CSRF, invalid transitions, stale writes and idempotency. |
| V5.1.1, V5.2.1–2, V5.3.1–2, V5.4.1–3 files | One upload feature accepts approved PDF, JPEG and PNG samples up to 5 MiB. Generated quarantine keys, version binding and parser and scanner checks govern promotion. The local application and reviewer journeys cover size and type restrictions, live ClamAV blocking, private downloads and 60-second, attachment-only reviewer URLs. Archive formats are outside the accepted types. |
| V6 authentication | `identity-smoke.mjs` passed account verification, password change and recovery, lockout, rates, mandatory staff MFA, OTP and recovery code replay guards, step-up, staff recovery and deactivation. Broader password screening is open under V6.2.4 and V6.2.12. The design makes MFA optional for demo customers, so V6.3.3 has only staff coverage. |
| V7–V9 sessions, authorization and tokens | The identity and journey tests cover Secure, HttpOnly, SameSite Strict cookies, refresh rotation and detected reuse, revocation, staff role boundaries, resource-level 404s and sensitive reviewer scopes. JWT validation pins the issuer, audience, symmetric signing algorithm and expiry. |
| V11 and V14 cryptography and data protection | Source review and application tests cover separate PAN encryption and deduplication keys, masked values, protected snapshots, staff-only document access, and cache controls. The isolated assistant regression covers minimized redacted context, synthetic provenance, guarded actions and manual support when redaction is unavailable. |
| V12 and V13 transport and configuration | Compose publishes the local portal, storage test endpoint and mail sink on loopback. Database privileges passed the runtime grant check. The portal hides Kestrel's default response header. The AWS deployment record covers restricted HTTPS, certificate renewal, private secrets, IAM, and backup restore. [Hosted verification](09-Deployment.md#hosted-demo) |
| V15 and V16 secure implementation, logging and errors | Locked npm and NuGet scans and Gitleaks passed. Local checks report sanitized, correlated requests and verify the append-only runtime permissions. The audit verifier checks the chain at startup and once daily. Database failure returned the expected 503 and recovered. The notification test passed five SMTP attempts, terminal payload removal and delivery after recovery. |

### Open items

- Password validation currently uses a small set of common prefixes and character-pattern checks. The 3,000-entry screening control in V6.2.4 and the broader breached-password check in V6.2.12 remain open. The identity smoke tests exercise the configured common-password rule and staff MFA. [ASVS authentication requirements](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x15-V6-Authentication.md)
- Customer MFA remains optional for the synthetic demo under the master guide. Level 2 MFA for customer access and hosted environment verification remain outside the local evidence.
- The package results cover the locked npm and NuGet dependency graphs. Container operating-system package advisories and the AWS service configuration were not assessed in this local pass.

### Reproduce the local checks

- Use the [isolated Compose setup](08-Testing-and-Evaluation.md#portal-acceptance-suites) to run the portal, application, identity, reviewer, notification and assistant checks on their respective fixtures. The [CI workflow](../.github/workflows/ci.yml) includes the runtime database permission check and a database outage/recovery check.
- Run `dotnet restore BankingPortal.sln --locked-mode -p:NuGetAuditMode=all`, `dotnet package list --project BankingPortal.sln --vulnerable --include-transitive --no-restore`, and `npm audit --prefix frontend --audit-level=low`. The local Gitleaks run scans project source and excludes Git-ignored credentials and test artifacts.
