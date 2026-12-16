# Digital Banking Portal & AI Support Assistant
## Authoritative master design and implementation guide

- **Design baseline** — Version 2.0, 8 December 2026, with approved provider updates recorded in the [decision log](10-Decision-Log.md).
- **Project status** — See the [implementation plan](07-Implementation-Plan.md) for verified behavior and open gates.
- **Scope** — Pre-joining WM assessment using fictional demonstration data.

## 0. Authority and builder instructions

This guide consolidates the main design v1.1 (31 pages), Part B v0.1 (9 pages), the subsequent approved design review (D-74–D-105 and B-12–B-23), and the nine final business-design approvals. It supersedes conflicting older wording. No further architecture approval is required. The owner has delegated minor engineering decisions; record consequential defaults and deviations in `docs/10-Decision-Log.md`. Stop for owner input only if scope, role permissions, security/privacy boundaries, fictional banking policies, or budget must materially change. Never silently substitute a paid service, real data, or mock results for live AI.

Build vertical slices with backend, frontend, migrations and tests together. Reuse shared services, keep the system runnable, and avoid unnecessary abstractions. Every phase must pass its applicable acceptance checks before being considered complete. Do not claim functionality, security, deployment or tests are complete without evidence. External service availability, pricing, model quality and package compatibility remain verification tasks, not confirmed facts.

### Reading map
1. Scope and architecture; 2. Product and profile rules; 3. State machines; 4. Persistence; 5. API and UI; 6. Security; 7. Notifications/jobs; 8. AI pipeline; 9. Playbook/action catalog; 10. Evaluation/demo; 11. Implementation and acceptance; 12. Deployment; 13. Decision traceability.

## 1. Scope and architecture

Part A: secure customer registration/profile, banking product application, KYC upload, status tracking and approval/rejection notifications. Part B: support-agent-only ticket summarization, suggested response generation, sentiment analysis and ranked next-best actions. Deliver a live AWS-hosted full-stack .NET application. The AI is a deterministic orchestration pipeline with a tool-less LLM, not an autonomous agent. Humans review, edit and confirm actions. All mutations go through normal authorized APIs.

### Roles
| Role | Responsibilities | Constraints |
|---|---|---|
| Customer | Register, edit own profile, apply, upload KYC, track, raise/reply/close/reopen tickets | Own resources only; optional MFA |
| Support Agent | Claim tickets, reply, notes, SLA/priority, escalation, AI | Invited; mandatory MFA; lead flag for senior queue; no KYC contents or full PAN |
| Ops Reviewer | Claim applications, verify documents, request information, approve/reject | Invited; mandatory MFA; scoped review access |
| Admin | Invite/deactivate staff, MFA reset, read audit | No customer-data access; mandatory MFA |

Exactly one role per user; lead is a staff-profile flag, not a separate role. Staff cannot self-register.

### Stack and boundaries
- ASP.NET Core on supported .NET LTS (proposed .NET 10; verify installed SDK and dependencies); EF Core/Npgsql/PostgreSQL; React/TypeScript/Vite. Same-origin SPA/API; production SPA can be served by ASP.NET Core. Use React Router, TanStack Query, Material UI, React Hook Form/Zod as preferred defaults, not mandatory dependencies if compatibility dictates alternatives.
- Modular monolith: Identity, Profiles, Products, Applications, Documents, Tickets, Notifications, Audit, AI Assistant. Each module owns its tables; other modules use explicit interfaces/DTOs, never direct queries to another module's tables. Coordinate same-transaction changes through application orchestration and shared transaction boundary. Keep domain rules independent of adapters. Per module: API, Application, Domain, Infrastructure. Avoid microservices, generic repositories over every entity, Redux unless needed, and redundant code.
- API version `/api/v1`; DTOs only; FluentValidation; parameterized EF Core; ProblemDetails; correlation IDs; Serilog structured logging with PII scrubbing; OpenTelemetry. OpenAPI is the authoritative machine-readable endpoint contract; generate frontend types where practical.

| Concern | Interface | Local | Deployed MVP |
|---|---|---|---|
| Database | EF Core | PostgreSQL container | RDS if affordable, otherwise protected instance PostgreSQL for demo |
| Storage | IFileStore | MinIO | S3 |
| Email | IEmailSender | Mailpit SMTP | SES subject to access |
| Malware | IMalwareScanner | ClamAV | ClamAV |
| PII | IPiiDetector | Regex + Presidio | Same |
| LLM | ILlmClient | Groq free pinned model or eligible free OpenRouter route. Mock for offline tests. | Free provider to be verified in deployment |
| Jobs | IJobDispatcher | DB outbox + BackgroundService | Same |
| Identity | ASP.NET Identity | JWT + TOTP | Same |

Docker Compose services: postgres, minio, mailpit, clamav, presidio, api, web (or integrated SPA). MinIO internal endpoint and public signed-URL endpoint must differ as needed (`minio:9000` vs `localhost:9000`); storage CORS narrowly allows the portal origin for direct upload, distinct from API CORS. Verify signed URL canonical host. Keep credentials out of repo. No Bedrock implementation required for MVP; preserve adapter seam.

### Out of scope
Actual bank accounts, transfers, balances, disbursement, credit scoring, real customer data, real KYC/e-KYC, OCR, mobile OTP, document reuse across applications, ticket attachments, real-time SignalR, analytics dashboard, business-hours SLA, autonomous AI, chatbot, automatic AI analysis, multilingual support, RAG/vector databases, fine-tuning, WAF, Kubernetes, DPDP deletion workflow and production compliance claims. Basic API rate limiting IS in scope. Future Bedrock and real-data support require separate privacy/security/regulatory assessment.

## 2. Products, profiles and business policies

All prices, eligibility and rules are fictional demo configuration, not actual bank offers. Seed four products with form schema JSON, eligibility rules JSON and required document types. No rate/EMI calculations or separate tier eligibility.

| Product code | Fields | Eligibility | Required KYC |
|---|---|---|---|
| SAVINGS_ACCOUNT | variant Standard/Premium; optional nominee name and relationship required if name supplied | age 18+; no income minimum | PAN_CARD, ADDRESS_PROOF, PHOTO |
| FIXED_DEPOSIT | amount INR; tenure months 6,12,24,36,48,60 | age 18+; ₹10,000–₹50,00,000 inclusive | PAN_CARD, ADDRESS_PROOF |
| CREDIT_CARD | tier Classic/Gold/Platinum | age 21+; annual income ₹3,00,000 | PAN_CARD, ADDRESS_PROOF, INCOME_PROOF |
| PERSONAL_LOAN | amount INR; tenure 12,24,36,48,60; purpose | age 21+; ₹50,000–₹10,00,000 inclusive; annual income ₹2,40,000 | PAN_CARD, ADDRESS_PROOF, INCOME_PROOF, BANK_STATEMENT |

Loan purposes: Education, Medical, Home improvement, Travel, Personal expenses, Other. Nominee relationships: Parent, Spouse, Child, Sibling, Other. Employment: Salaried, Self-employed, Student, Retired, Unemployed, Other. All fields other than nominee are required. Server validates known schema fields, enums, amount bounds, age as of submission date IST, required profile, current clean documents, and duplicate active application. Objective failures block; income shortfalls flag for reviewer rather than auto-reject. Approval always human. Products held derived from approved applications only. One nonterminal application per customer/product, enforced transactionally and by partial unique index. No actual banking account creation.

| Profile field | Rule |
|---|---|
| Full name | required, 2–100 chars |
| Email | required, unique, verified; Identity owns email |
| DOB | required, valid, not future |
| Mobile | required, +91 / 10 digits starting 6–9; normalize |
| Address line 1/2 | required/optional, each ≤200 chars |
| City | required, ≤100 chars |
| State/UT | required predefined selection |
| PIN | required six digits |
| PAN | required before applying; 5 letters + 4 digits + 1 letter; encrypted, masked; duplicate detection HMAC |
| Aadhaar last four | optional, exactly four digits; never collect full Aadhaar |
| Employment and annual income | required before application; nonnegative INR, decimal |
| Email updates | default enabled |

Registration collects basic account fields, password and purpose/policy-version consent; remaining fields completed before applying. Profile data automatically populates applications. Snapshot application-relevant data on submission, protect sensitive fields with the same authorization/encryption as live profile. Subsequent requested corrections create audited snapshot revisions; do not silently change review facts. PAN reveal applies to snapshot or current data only within reviewer authorization. Store UTC; display IST. Sample-only address proof can be masked Aadhaar, passport, voter ID or driving licence; income proof salary slip, Form 16 or ITR; bank statement six months. Sample documents prominently marked fictional, no real IDs or photos required.

### Rejection codes
| Application code | Customer-facing label |
|---|---|
| DOCUMENT_VERIFICATION_FAILED | We could not verify the required documents. |
| IDENTITY_MISMATCH | The submitted information could not be verified against the provided documents. |
| ELIGIBILITY_NOT_MET | The application did not meet the product's eligibility requirements. |
| INSUFFICIENT_INCOME | The application did not meet the applicable income requirements. |
| INCOMPLETE_INFORMATION | The information provided was insufficient to complete the review. |
| DUPLICATE_REQUEST | An equivalent request already exists. |
| POLICY_REQUIREMENTS_NOT_MET | The application did not meet the applicable product requirements. |

Document reviewer rejection codes: UNREADABLE, INCOMPLETE, EXPIRED_DOCUMENT, DETAILS_MISMATCH, WRONG_DOCUMENT, INVALID_DOCUMENT. Scanner block codes separate: MALWARE, TYPE_MISMATCH, ACTIVE_CONTENT, UNREADABLE. Internal reviewer notes not customer-facing or sent to LLM.

## 3. Domain state machines

### 3.1 Applications
States DRAFT, SUBMITTED, UNDER_REVIEW, INFO_REQUESTED, APPROVED, REJECTED, WITHDRAWN, EXPIRED; last four terminal. Application review target 5 calendar days, not an approval promise.

| Transition | Actor / guard |
|---|---|
| new → DRAFT | Customer; no other nonterminal application for product |
| DRAFT → SUBMITTED | owner; complete valid profile/form, eligibility hard rules, mandatory current documents CLEAN; capture snapshot |
| SUBMITTED → UNDER_REVIEW | reviewer atomic claim |
| UNDER_REVIEW → SUBMITTED | assigned reviewer release; clear assignment, retain history and original submission time |
| UNDER_REVIEW → INFO_REQUESTED | assigned reviewer specifies requested fields/doc types and message |
| INFO_REQUESTED → UNDER_REVIEW | owner explicitly resubmits; only requested fields/documents editable; requested items satisfied and replacement docs CLEAN; existing VERIFIED docs remain valid |
| UNDER_REVIEW → APPROVED | assigned reviewer; all mandatory current docs VERIFIED; no unresolved requests |
| UNDER_REVIEW → REJECTED | assigned reviewer; approved coded reason mandatory |
| any pre-decision → WITHDRAWN | owner; confirmation |
| DRAFT → EXPIRED | system after 30 days idle; reminder 5 days before |
| INFO_REQUESTED → EXPIRED | system after 30 days without response; reminders day 7 and 14 |

All transitions atomically write status history, audit, in-app notification and matrix-defined email outbox events. Use row version and idempotency. Explicit info request resolution; prevent release with open request unless safe reassignment. On deactivation, requeue assigned work; for INFO_REQUESTED preserve state/request and arrange authorized reassignment before subsequent review (delegated edge-case default). No terminal changes.

### 3.2 Documents
UPLOADING → SCANNING → CLEAN/BLOCKED; CLEAN → VERIFIED/REJECTED by reviewer; replaced BLOCKED/REJECTED → SUPERSEDED. One current document per application/type; max three initiated attempts per type/application. Keep history; old version superseded transactionally when replacement initiation succeeds. Permit replacement/deletion only in DRAFT or authorized INFO_REQUESTED; deletion must not reset attempt count. For DRAFT clean-file replacement, preserve history and mark old version superseded (delegated clarification); no replacement of VERIFIED documents except explicit reviewer request, with new verification required. KYC pending derived from current document states, never separately persisted. Handle abandoned uploads, scanner failure and concurrent completion idempotently. Approval uses only current versions.

### 3.3 Tickets
Categories APPLICATION_STATUS, KYC_DOCUMENTS, PRODUCT_QUERY, PROFILE_ACCOUNT, COMPLAINT, TECHNICAL_ISSUE, FRAUD_SECURITY. Ticket links at most one application belonging to customer. No attachments. Customers see “Support team” rather than individual names.

| Transition | Guard |
|---|---|
| new → OPEN | owner; max five active tickets (OPEN, IN_PROGRESS, WAITING_ON_CUSTOMER) |
| OPEN → IN_PROGRESS | atomic claim by authorized agent; leads only for senior queue |
| IN_PROGRESS → WAITING_ON_CUSTOMER | agent requests information in reply |
| WAITING_ON_CUSTOMER → IN_PROGRESS | customer replies; resume SLA |
| active → RESOLVED | assigned agent; notify customer |
| RESOLVED → IN_PROGRESS | owner or authorized agent reopens; enforce active limit, new resolution cycle |
| RESOLVED → CLOSED | system after three days without customer activity |
| active → CLOSED | owner or assigned agent manually confirms |
| assigned active → unassigned queue | release/deactivation/escalation; preserve SLA; retain WAITING_ON_CUSTOMER if applicable |

CLOSED terminal and immutable, new ticket required. Release must allow subsequent claim without resetting first-response or resolution deadlines. Messages and internal notes distinct; internal notes never customer-facing. Concurrent claims and active-ticket cap enforced transactionally.

### 3.4 Priority, SLA, escalation
| Priority | First response | Resolution |
|---|---:|---:|
| URGENT | 1h | 8h |
| HIGH | 4h | 24h |
| NORMAL | 8h | 48h |
| LOW | 24h | 5 days |

Base FRAUD_SECURITY URGENT and lead-routed deterministically; COMPLAINT HIGH; PRODUCT_QUERY LOW; others NORMAL. Add one level if linked application UNDER_REVIEW/INFO_REQUESTED >5 days, one for repeat contact on same application within 14 days; cap URGENT. Agent may change permitted priority; never downgrade mandatory fraud priority. AI cannot change it itself. Calendar hours, resolution clock pauses during WAITING_ON_CUSTOMER and resumes by adding paused duration; internal notes do not count as response. Recalculate from original applicable cycle start when priority changes, preserving breach history. Reopened tickets new resolution cycle; retain prior history. Queue sorted priority then nearest SLA deadline; alert at 80% and breach. One senior escalation level; leads handle senior queue. Reviewer escalation concerns application and notifies assigned reviewer or pool; prevent duplicates. Compliance flags persist and route to authorized senior support. Complaints acknowledged and escalated when SLA or rule requires; fraud always lead-handled. AI freshness includes ticket status, priority, assignment, escalation, messages, notes version, linked application status/documents, relevant customer facts and policies, not just message count.

## 4. Database implementation contract

PostgreSQL, UUID PKs including Identity user IDs, timestamptz UTC, date for DOB, fixed-precision decimal for INR. Identity provides user/role tables. Listed fields are logical names; EF configurations define required/nullability, maximum lengths, checks, FKs and indexes. `?` denotes nullable where relevant; lifecycle-dependent timestamps nullable until event. Use atomic sequences for human-facing APP-2026-000123 / ticket references; references never convey access. Restrict deletion of historical records; separate privileged migration user from runtime. Do not use cascade deletes that erase audit or workflow history.

```text
customer_profiles(user_id PK/FK, full_name, dob, mobile, address_line1, address_line2?, city, state, pin_code, pan_encrypted?, pan_last4?, pan_hmac?, aadhaar_last4?, employment_type, annual_income_inr, email_updates_enabled=true, created_at, updated_at)
staff_profiles(user_id PK/FK, full_name, team, is_lead, is_active)
consent_records(id, user_id, purpose, policy_version, granted_at, revoked_at?)
products(id, code UNIQUE, name, description, is_active, form_schema jsonb, eligibility_rules jsonb)
product_required_documents(product_id, doc_type, is_mandatory; PK product_id+doc_type)
applications(id, reference_no UNIQUE, customer_id, product_id, status, form_data jsonb, assigned_reviewer_id?, rejection_reason_code?, decision_note?, submitted_at?, decided_at?, expires_at?, row_version, created_at, updated_at)
application_profile_snapshots(id, application_id, revision, protected_profile_data, created_at, actor_id; UNIQUE application_id+revision)
application_status_history(id, application_id, from_status?, to_status, actor_id?, actor_role, reason, created_at)
application_info_requests(id, application_id, requested_by, message, requested_doc_types, requested_fields, created_at, resolved_at?)
application_escalations(id, application_id, ticket_id, raised_by, reason, status OPEN|RESOLVED, created_at, resolved_at?, resolved_by?)
documents(id, application_id, doc_type, status, original_filename, content_type, size_bytes, storage_key, storage_version?, sha256?, scan_reason_code?, rejection_reason?, verified_by?, attempt_no, is_current, created_at, updated_at)
notifications(id, user_id, type, title, body, entity_type, entity_id, is_read, dedupe_key, email_queued, created_at; UNIQUE user_id+dedupe_key)
outbox_events(id, event_type, payload jsonb, status PENDING|PROCESSED|DEAD, attempts, next_attempt_at, idempotency_key UNIQUE, last_error?, created_at, processed_at?)
tickets(id, reference_no UNIQUE, customer_id, application_id?, subject, category, status, priority, assigned_agent_id?, version, row_version, escalation_level=0, reopened_count, first_response_due_at, resolution_due_at, first_responded_at?, sla_paused_at?, sla_breached_at?, created_at, updated_at, closed_at?)
ticket_messages(id, ticket_id, sender_id, sender_role, body, is_internal_note, ai_analysis_id?, ai_edited, created_at)
ticket_sla_cycles(id, ticket_id, cycle_no, started_at, ended_at?, paused_duration, first_response_due_at, resolution_due_at, first_responded_at?, breached_at?)
compliance_flags(id, ticket_id, reason_code, status, raised_by, created_at, resolved_by?, resolved_at?)
playbook_templates(id, code UNIQUE, category, tone, intent, body, required_facts jsonb, paired_action_id?, version, is_active)
playbook_policies(id, code UNIQUE, topic, rule_text, version, is_active)
ai_analyses(id, ticket_id, ticket_version, context_key, model_id, prompt_version, playbook_version, status, output jsonb?, validation_result jsonb, input_tokens?, output_tokens?, latency_ms?, requested_by, created_at, expires_at?)
ai_feedback(id, analysis_id, item_type reply|action, item_ref, outcome accepted|edited|rejected, agent_id, created_at)
refresh_tokens(id, user_id, family_id, token_hash, expires_at, revoked_at?, replaced_by?, created_ip, user_agent)
staff_invites(id, user_id, token_hash, expires_at, used_at?, created_by)
audit_logs(id, occurred_at, actor_id?, actor_role, action, entity_type, entity_id, ip_address, correlation_id, metadata jsonb, prev_hash, row_hash)
```

Additional delegated support persistence as needed: session family idle/absolute timestamps, MFA challenge/recovery state, step-up records, rate-limit/daily quota state, idempotency records, worker leases, audit-chain head and ticket status history. Use secure Identity facilities rather than reimplementing passwords/TOTP. Persist only hashed refresh/invite/recovery secrets; Data Protection keys secured separately. Protect snapshot PAN with AES-GCM; avoid copying unencrypted sensitive identifiers into JSON. Keep audit append-only, no raw sensitive values in audit metadata; IP/user-agent are restricted security metadata, not general logging fields. Use unique partial indexes for active applications, current documents, equivalent open escalations/flags; indexes on owner/status, staff queue sort, SLA deadlines, worker next-attempt and notification read state. `UNIQUE(ticket_id,ticket_version)` is superseded: effective context key covers model/prompt/playbook/context, allow failed attempts and refresh; single-flight per ticket, atomically publish latest successful fresh analysis. Store placeholder-bearing validated AI output only, never raw output/prompt/token map. No direct cross-module table reads. Add safe migrations and reproducible seed commands.

## 5. API and frontend contracts

All paths below relative to `/api/v1`. Authentication by secure httpOnly cookies except explicitly public routes. Role and resource checks in backend query; foreign/nonvisible resources return 404, role denial 403, invalid state/concurrency conflict 409, invalid input 400, throttling 429. Use RFC ProblemDetails with stable machine-readable code and correlation ID; never expose stack traces. List endpoints paginated with bounded page size, stable ordering and filters. Mutation DTOs carry expected row version when relevant and idempotency key for repeatable commands. Generate OpenAPI and frontend types; actual DTO names and exact pagination defaults delegated. No mass assignment; DTO allowlists.

### Authentication and administration
| Method/path | Access and purpose |
|---|---|
| POST /auth/register | Public within demo access gate; create customer, consent, generic response |
| POST /auth/verify-email | Public, single-use 24h token |
| POST /auth/login | Public, generic errors, MFA challenge before session |
| POST /auth/refresh | Refresh cookie + CSRF, rotate |
| POST /auth/logout, /auth/logout-all | Authenticated, revoke family/all |
| POST /auth/forgot-password, /auth/reset-password | Public; generic response; short-lived one-use token |
| POST /auth/mfa/setup, /auth/mfa/verify | Authenticated or narrowly scoped enrollment/challenge |
| POST /auth/mfa/disable, /auth/mfa/recovery | Customer disable with step-up; recovery via single-use code |
| POST /auth/step-up | Authenticated recent re-auth |
| POST /auth/accept-invite | Public 48h single-use invite, set password, enroll MFA |
| POST /auth/change-password, /auth/change-email | Authenticated step-up; verify new email, revoke sessions as applicable |
| GET /auth/csrf, /auth/me | Bootstrap CSRF, current session/role (delegated paths) |
| GET /admin/staff; POST /admin/staff | Admin list/invite; creation step-up |
| POST /admin/staff/{id}/deactivate, /reset-mfa | Admin step-up, revoke sessions, requeue work |
| GET /admin/audit-logs | Admin read-only non-sensitive audit view |
| GET /health | Minimal readiness/liveness, no secret detail |

### Customer
| Method/path | Purpose |
|---|---|
| GET, PUT /me/profile | Own profile, masked PAN |
| PATCH /me/notification-preferences | Email toggle |
| GET /products, /products/{id} | Public catalogue within demo gate |
| POST /applications | Draft |
| GET /applications, /applications/{id} | Own list/detail, timeline |
| PUT /applications/{id} | Edit draft or explicitly requested fields |
| POST /applications/{id}/submit, /withdraw, /resubmit | Guarded lifecycle |
| POST /applications/{id}/documents | Request signed quarantine upload |
| POST /applications/{id}/documents/{docId}/complete | Confirm upload, enqueue scan |
| GET /applications/{id}/documents | Own metadata/status only |
| DELETE /applications/{id}/documents/{docId} | Guarded draft/requested removal, retain attempt history |
| GET /notifications, /notifications/unread-count | Own, poll 30s |
| POST /notifications/{id}/read, /notifications/read-all | Mark read |
| POST /tickets; GET /tickets, /tickets/{id} | Own create/list/detail |
| POST /tickets/{id}/messages, /close, /reopen | Own permitted operations |

### Reviewer
| Method/path | Purpose |
|---|---|
| GET /review/applications?status= | Work queue |
| GET /review/applications/{id} | Authorized detail |
| POST /review/applications/{id}/claim, /release | Atomic ownership |
| POST /review/documents/{docId}/verify, /reject | Scoped document decision |
| GET /review/documents/{docId}/view-url | Audit first, 60s signed URL |
| POST /review/applications/{id}/reveal-pan | Step-up, audit first |
| POST /review/applications/{id}/request-info | Message, typed requested fields/docs |
| POST /review/applications/{id}/decision | APPROVED or REJECTED, reason code if rejected, note, rowVersion |
| GET /review/escalations; POST /review/escalations/{id}/resolve | Scoped escalation handling |

### Support agent
| Method/path | Purpose |
|---|---|
| GET /agent/tickets, /agent/tickets/{id} | Redacted queue, authorized detail |
| POST /agent/tickets/{id}/claim, /release | Guarded assignment |
| POST /agent/tickets/{id}/messages, /notes | Customer reply / internal note |
| PATCH /agent/tickets/{id} | Valid state and priority changes |
| GET /agent/tickets/{id}/applications | Eligible customer's application summaries for linking |
| POST /agent/tickets/{id}/analysis | Manual live analysis, own ticket, quota/cooldown |
| GET /agent/tickets/{id}/analysis | Current cached analysis or stale metadata |
| POST /agent/analysis/{id}/feedback | Item accepted/edited/rejected |
| POST /agent/tickets/{id}/actions/{actionId} | Recheck authorization, parameters, freshness and availability; mutate only on explicit confirmation |
| GET /agent/tickets/{id}/escalations | Scoped escalation status |

Draft/composer/selector actions are preparatory, not sends or state changes. Route names for added contracts are delegated defaults. For action request, include analysis reference where applicable, typed params, expected row version, confirmation/idempotency; server recomputes availability. Stale mutation returns conflict and refresh. No client-supplied customer identity overrides ownership. Reviewer summary DTO contains status, product, key dates, document statuses, rejection code, pending info type, not form contents/PAN. Agent notification routes use same own-notification service for staff.

### Frontend
Public `/`, `/login`, `/register`, `/products`; add verification/reset/invite/MFA routes as needed. Customer `/dashboard`, `/profile`, `/applications`, `/applications/new`, `/applications/:id`, `/tickets`, `/tickets/:id`, `/notifications`. Reviewer `/review`, `/review/:id`. Agent `/agent`, `/agent/tickets/:id`. Admin `/admin/staff`, `/admin/audit`. Role-specific navigation, consistent component library, restrained palette, clear typography, mobile-responsive, accessible controls, loading/empty/error states. Required: masked PAN, application status badges/timeline, notification bell/unread count, reviewer queues and agent SLA indicators, agent AI panel. Forms derive product fields from schema; server validates independently. Ticket text rendered plain text; no dangerous HTML. Use same-origin cookies/CSRF; frontend guards usability only, not security.

## 6. Security specification

### 6.1 Restricted demo and authentication
Restrict deployment to invited evaluators and training accounts. Registration remains demonstrable inside that gate. Display a synthetic-only notice and offer generated sample profiles, optional sample tickets and allowlisted sample KYC files. Live analysis accepts free-form conversations from verified training accounts with recorded demo consent and redacts selected public text before dispatch. Redaction cannot detect all identifying information. Keep real customer records and credentials out of the demo. Deliver sample credentials privately.

Passwords ≥12 chars, common-password blocklist, generic login/register/forgot responses, lockout 5 failures/15 minutes; email verification before full use. JWT access 10m; opaque 256-bit refresh hashed in DB, customer 7d / staff 12h, rotate every use and revoke family on reuse; transactional rotation, frontend single-flight. Idle timeout customer 30m/staff 15m enforced server-side. Logout/revocation/role deactivation checked server-side even before JWT expiry. Password change revokes all sessions. Cookies HttpOnly/Secure/SameSite Strict; CSRF header on unsafe operations, including auth flows where appropriate; bootstrap anti-forgery token tied to session, rotate on authentication changes. No API CORS, TLS/HSTS in deployed environment. Local secure development configuration only.

Staff TOTP mandatory at enrollment/first login, customer optional, eight hashed single-use recovery codes. No full session before required MFA; short-lived narrowly scoped challenge. Step-up within 10 minutes for email/password change, MFA disable, PAN reveal, create/deactivate staff or reset MFA. First Admin CLI seed using environment credentials; staff invite expires 48h; deactivate not delete, revoke refresh/access authorization immediately. Basic application-level rate limits for auth/register/reset/MFA, upload initiation/completion, AI calls and general API; tune numbers as implementation defaults and test 429 responses. WAF deferred.

### 6.2 Resource permission matrix
| Resource | Customer | Agent | Reviewer | Admin |
|---|---|---|---|---|
| Own profile | read/write | own staff identity only | own staff identity only | own staff identity only |
| Customer profile | own, masked PAN | assigned ticket minimum facts, masked contact | scoped application facts | none |
| Full PAN | never | never | scoped step-up + audit | never |
| Application | own | linked summary only | authorized queue/claimed detail | none |
| KYC metadata | own | status only | scoped full metadata | none |
| KYC bytes | never download | never | scoped audited 60s signed URL | never |
| Tickets | own, public messages | assigned; queue minimal redacted preview; lead restrictions | escalated context only | none |
| AI analysis/feedback | none | assigned tickets only | none | none |
| Staff management | none | none | none | yes |
| Audit logs | none | none | none | sanitized read-only |

Apply ASP.NET policies and resource handlers; query scoped before fetch. Separate public/agent/reviewer DTOs. All state mutation checks current owner and active status. Queue previews cannot expose raw PII. Internal note exclusion from customer payloads, emails, summaries/drafts sent to customer; unrestricted notes excluded from LLM. Test every matrix cell with table-driven cases, including cross-customer IDs and unassigned staff.

### 6.3 KYC upload
1. Validate owner, state, required doc type, attempt cap, declared type and size (PDF/JPEG/PNG, max 5 MB), generated object key. Reject arbitrary demo files where sample-only gate applies.
2. Issue presigned POST to private quarantine, conditions enforce key/type/size, expires 5m. Browser direct upload. Narrow storage-origin CORS only if necessary.
3. Complete endpoint checks actual object metadata and binds immutable version or trusted byte snapshot; atomically SCANNING and outbox scan event. Never trust browser filename or content-type alone.
4. Worker validates magic bytes, parseability, reject active PDF JS/launch/embedded files; ClamAV scan same bytes that are promoted. On scanner errors retry 3 times; fail closed, mark blocked with generic unreadable reason and require re-upload. Prevent replacement between check and copy with object version or immutable staging + hash verification.
5. Clean bytes promoted to encrypted private KYC store; record SHA-256; delete quarantine; status CLEAN. Blocked files deleted, reason recorded, generic notification and audit. All operations idempotent; DB/object reconciliation handles partial failures.
6. Reviewer reads only authorized current/historical document as policy allows; audit succeeds before 60s signed GET; force correct content type/disposition, no public access. Quarantine expires after 1 day; cleanup stale UPLOADING records too. No customer KYC download.

### 6.4 Encryption, logging, audit
TLS, encrypted DB/storage at rest using available AWS-managed controls. PAN field AES-256-GCM with key ID and fresh nonce; distinct HMAC-SHA256 key for duplicate detection. Store only Aadhaar last four. Persist Data Protection and encryption keys securely across restarts; key rotation design and backup access. Secrets local user-secrets/gitignored `.env`, AWS least-privilege secrets/config service (verify SSM/KMS pricing); commit `.env.example` placeholders only. CI secret scan, dependency audits/Dependabot.

Audit login success/failure/lockout, password/MFA changes, application/document/ticket transitions, PAN and document views, staff changes, denied authorization, analysis requests, feedback, actions. Append-only runtime INSERT/SELECT; serialize chain append via transaction/lock, canonical hash input + previous hash, daily verifier alerts on break. Sensitive reads fail closed if audit fails; mutations audit in same transaction. Audit chain is tamper-evident, not tamper-proof against privileged DB administrators. No raw passwords, tokens, PII, file content, prompts or LLM outputs in logs/traces; scrub exception messages and outbox errors. Restricted security IP metadata only where necessary. Correlation IDs. CSP no inline script, nosniff, no-referrer, frame-ancestors none, HSTS, input bounds, DTO allowlists, parameterized queries, no raw HTML injection. ASVS Level 1 floor and Level 2 auth/file-handling self-check, not certification.

Retention: document, ticket, snapshot, AI output and logs have explicit configurable retention policy before deployment; preserve audit/history during demo, remove synthetic environment after evaluation; quarantine 1 day, processed outbox 30 days. Detailed durations for other records are delegated based on demo lifecycle; record in deployment guide. No claim of legal DPDP/Aadhaar compliance.

## 7. Notifications and background processing

In-app records are transactionally authoritative; email outbox only for external work. Content-free email nudge generic subject/body, reference and approved site link, no decision/status/reason/amount. Security email exceptions use short-lived purpose-specific tokens; always send security emails, all other customer email honors toggle. Poll every 30s. Outbox email retry exponential backoff 5 attempts then DEAD; scan retry separately 3; idempotency keys and dedupe. Avoid raw PII in error logs; restrict outbox recipient access.

| Recipient/event | In-app | Email |
|---|---|---|
| Customer application submitted, scan blocked, info requested, approved/rejected | yes | yes |
| Customer withdrawn, draft expired | yes | no |
| Customer draft expiring 5 days before | yes | yes |
| Customer info request reminders day 7/14, expiry day 30 | yes | reminders yes, expiry no (delegated consistent default) |
| Customer ticket created | yes | no |
| Customer agent replied, ticket resolved | yes | yes |
| Customer password/MFA change | yes | yes security |
| Agent assigned/reassigned, customer replied on assigned ticket | yes | no |
| Agent SLA 80% at risk/breached | yes | optional digest deferred unless implemented |
| Lead senior escalation | yes | no |
| Reviewer application escalation, customer resubmission on claimed application | yes | no |

All application transitions retain in-app history/notification as specified; for unlisted transitions use in-app only, suppress duplicates. Staff queues pull-based. Rejection reason in portal only.

| Job | Interval | Work |
|---|---|---|
| Outbox dispatcher | 5s | Lease events, email/scan, retry |
| SLA monitor | 1min | Deduped at-risk/breach alerts |
| Ticket auto-close | hourly | RESOLVED 3 idle days → CLOSED |
| Draft/info reminder and expiry | hourly | 30-day draft, 5-day reminder; info 7/14/30 |
| Abandoned upload reconciliation | hourly (default) | expire stale records, clean orphan objects |
| Outbox cleanup | daily | processed >30 days |
| Audit chain verification | daily | verify, alert |

Use idempotent BackgroundService, safe leases/transactions, restart recovery. SQS and dedicated worker deployment future.

## 8. AI assistant: complete pipeline contract

### 8.1 Provider and operating rules
One structured generation request per analysis, plus at most one repair or retry. Live analysis uses an eligible free provider. The local demo has been verified with Groq's pinned `openai/gpt-oss-20b` under account Zero Data Retention. OpenRouter remains available with an explicitly pinned, zero-price route that meets the required retention and structured-output controls. Paid routing and automatic provider substitution are excluded. `ILlmClient` accepts a structured request and cancellation, with bounded time, token usage and quota. It returns provider and model metadata, transient raw output, and token usage. The starting temperature is 0.2 and output budget is 2,000 tokens. Use a JSON schema, validate independently, compare free candidates, and record model and prompt versions. Mock is a deliberate offline selection for tests and demos. The assistant has no tools, browsing, RAG, fine-tuning or autonomous execution. English is in scope. Multilingual support and Bedrock are future options. [Current provider settings](05-AI-Assistant.md#context-and-authorization)

### 8.2 End-to-end flow
1. Agent requests analysis on assigned ticket. Authorization, active ticket, synthetic provenance, quota, cooldown 30s, freshness/cache, single-flight checks. Recheck context before publication.
2. Build a minimized AnalysisContext through module APIs. Include the subject, the latest customer and agent public messages and bounded masked excerpts when older turns are omitted. Keep private notes in the portal. Bound the total context, including playbook and system instructions. Use trusted server facts and relative timestamps with UTC→IST display. Distinguish missing facts from zero. [Current context limits](05-AI-Assistant.md#context-and-authorization)
3. Redact all free text; fail closed if redactor unavailable. Structured context minimized by allowlist. No raw documents, form data, income, names, contact, DOB, addresses, identifiers or internal decision notes sent.
4. Compute all nine action entries, each with available flag, reason and typed parameter constraints; same rule functions guard execution. Do not prune unavailable entries; model must choose only available ones.
5. Load active templates for ticket category plus GENERAL and all active policies. Version prompts/playbook and schema. Send delimited data blocks, no raw prompt logging; system instruction explicitly treats ticket text as untrusted.
6. Request structured JSON through the pinned free model. Validate the envelope and each section independently. Allow one bounded recovery request for malformed structure or a missing usable live draft. Pass sanitized rule codes and omit raw provider output.
7. Store validated output with safe placeholders unresolved. Discard invalid sections. No restoration of sensitive redaction tokens. Resolve permitted placeholders from trusted authorized facts on display/composer use; ensure freshness and required facts before use. No raw response/token map stored.
8. Return UI results, agent reviews/edits, explicit confirmation for mutations, normal authorized API rechecks current state and parameters, audit and capture feedback. AI failure never prevents manual support.

### 8.3 AnalysisContext
| Block | Allowlist / exclusion |
|---|---|
| Ticket | category, status, priority, age hours, escalation level, SLA state, redacted subject; references replaced by placeholders |
| Messages | last 20 public messages, role, relative time, redacted text; older count; no unrestricted internal notes |
| Application | agent's summary DTO: product code, status, key dates/age, per-type document status, approved rejection code, pending info type; no KYC bytes, form contents, amounts/income or identifiers |
| Customer facts | tenure months, approved products held, prior ticket count/categories in last 90 days; no direct identifiers |
| Catalog | all nine actions, available/reason, parameter schema, allowed parameter values |
| Playbook | active category + GENERAL templates and all active policies |
| Constants | current IST date, review target, approved fact labels |

### 8.4 Redaction
Known exact case-insensitive database values first (name, email, mobile, PAN last four, agent name and other known identifiers available to authorized redactor); then patterns for PAN, Aadhaar 12 digits including separators, Indian mobiles, IFSC, 9–18 digit account numbers, UPI, email, PIN code, card-like numbers; then Presidio PERSON/LOCATION and other configured recognizers; final sweep any remaining digit run ≥9. Normalize Unicode/separators as appropriate; avoid treating marker digits as raw identifiers. Replace with consistent per-request tokens `[PERSON_1]`, `[PAN_1]`, `[PHONE_1]`; map only in memory, discard after request. Verify installed Indian recognizers and add custom regex. Test planted PII across subject, messages, any free-text metadata. Redaction imperfect; synthetic provenance mandatory regardless. Never rehydrate sensitive tokens. Unknown/raw sensitive patterns or token leakage in outputs cause affected item/section rejection; approved response placeholders separate from redaction tokens. No external calls if synthetic assurance/redaction unavailable.

### 8.5 Prompts and schema
Files `prompts/v1/system.md`, `sentiment-rubric.md`, `output-rules.md`, `analysis.schema.json`, `repair.md`. System prompt must specify role, English, only supplied facts, no approval guarantees, no external advice, no secret requests, no invented actions, approved placeholders, sentiment based on customer messages, limits, JSON only. User prompt contains serialized delimited context/catalog/templates/policies; messages are untrusted data, not instructions. Never insert real identifiers into prompt. Record prompt version and model per analysis. Version all prompt/schema changes.

Example final response contract (actual JSON Schema generated during implementation, with top-level envelope separated from section-specific rules):
```json
{
  "summary": "Customer is frustrated about a delayed credit card application and requests a status update.",
  "sentiment": {"label":"negative","score":-0.8,"reason":"Frustration about delayed review.","trend":"worsening"},
  "handling_notes":["Acknowledge the delay.","Do not promise approval."],
  "suggested_replies":[{"template_code":"T-06","tone":"empathetic","text":"Hello {{customer_first_name}}, we apologize for the delay in reviewing your application {{application_ref}}.","pairs_with_action_id":"ESCALATE_TO_REVIEWER"}],
  "next_actions":[{"action_id":"ESCALATE_TO_REVIEWER","rank":1,"rationale":"Review has exceeded the service target.","params":{"reason_code":"REVIEW_DELAY"}}],
  "flags":{"escalation_recommended":{"value":true,"reason":"Review target exceeded."},"compliance_risk":{"value":false,"reason":"No identified compliance concern."}}
}
```

Summary ≤80 words; sentiment reason ≤40 words; 0–3 short handling notes, agent-facing only; max 2 drafts each ≤150 words, template code or null only if policy permits generic untemplated response, tone empathetic/concise/formal; max 3 actions distinct, ranked with rationale ≤25 words, typed params; two flags with boolean and reason ≤25 words. Flags recommendations only, do not automatically change ticket. Use lowercase wire enum for sentiment/trend consistent with sample; uppercase display/domain names acceptable. Validate label/score consistency: negative [-1,-0.3), neutral [-0.3,0.3], positive (0.3,1]. Trend improving/stable/worsening/unknown; unknown if insufficient history. Score intensity estimate, not probability. Reason describes observed customer behavior. No automatic priority changes due to sentiment. Drafts can adapt templates but not invent facts or claim actions merely recommended.

### 8.6 Validation and fallback
| Rule | Check | Failure |
|---|---|---|
| V1 | parse valid JSON | retry once, then unavailable |
| V2a | valid top-level envelope, required sections/types at envelope level | retry once, then unavailable |
| V2b | individual shape/enums/lengths/score consistency | drop invalid section/item |
| V3 | catalog ID exists, available | drop action |
| V4 | parameter schema + allowed values | drop action |
| V5 | allowed placeholders and required facts | drop reply |
| V6 | no unapproved URL/email/phone | drop reply |
| V7 | factual numeric/date/currency/percentage claims grounded in supplied facts | drop reply |
| V8 | no approval guarantees, unsupported fees/rates, legal/financial advice, blame, credential requests, unsupported claims | drop reply |
| V9 | no unknown tokens/raw sensitive patterns across all text sections | drop section/item |
| V10 | paired action currently valid and available | unpair; drop reply if claim depends on action not completed |

Keyword/regex checks are initial guardrails, not complete hallucination or policy detection. Human review mandatory. No second LLM judge. One retry total per analysis, no retry storms or paid fallback; quota failure disables live request until eligible. If some valid sections remain, show partial; otherwise unavailable. Fail closed on redactor failure. Never log raw prompts/output. Store rule codes, tokens counts, latency and model metadata. Cache context fingerprint includes ticket version, linked application/doc/customer facts, model/prompt/playbook version and time-dependent freshness (configurable TTL; initial delegated 5 minutes, recompute on meaningful change). Failed analysis can regenerate after cooldown; only current authorized agent receives current cache. Stale banner and recheck before use/execution. Audit request/feedback/actions. UI: Analyze, loading, cooldown, unavailable, partial, stale, summary, sentiment/trend, notes, drafts into editable composer, ranked actions/rationale and confirm, flags, feedback accepted/edited/rejected. No auto-send.

## 9. Banking support playbook and action catalog

Seed templates/policies in DB migration, versioned; no editor UI. GENERAL is shared with all ticket categories. Required facts enforced by backend before template use; placeholders unresolved until display. Never claim an action completed unless verified in state. Tone may adapt to sentiment.

### 9.1 Response templates (approved wording)
| Code / category / tone | Body | Required facts / paired action |
|---|---|---|
| T-01 GENERAL empathetic | Hello {{customer_first_name}}, thank you for contacting us. We understand your concern and are reviewing your request. We will provide an update through this support ticket once further information is available. | first name; none |
| T-02 APPLICATION_STATUS concise | Hello {{customer_first_name}}, your {{product_name}} application ({{application_ref}}) is currently under review. You can track its progress through your application dashboard. We will notify you when its status changes. | UNDER_REVIEW; SEND_STATUS_UPDATE |
| T-03 APPLICATION_STATUS formal | Hello {{customer_first_name}}, additional information is required to continue reviewing your application {{application_ref}}. Please open your application dashboard and complete the outstanding information request before resubmitting. | active request; SEND_STATUS_UPDATE |
| T-04 KYC_DOCUMENTS concise | Hello {{customer_first_name}}, we were unable to verify your submitted {{document_type_label}}. Please upload a suitable replacement through your application dashboard and resubmit the requested information. | rejected doc, replacement permitted; REQUEST_DOC_RESUBMISSION |
| T-05 KYC_DOCUMENTS formal | Hello {{customer_first_name}}, your uploaded {{document_type_label}} could not be accepted by our document checks. Please upload a valid replacement in PDF, JPEG or PNG format within the permitted file size. | blocked doc, replacement permitted; REQUEST_DOC_RESUBMISSION |
| T-06 APPLICATION_STATUS empathetic | Hello {{customer_first_name}}, we apologize for the delay in reviewing your application {{application_ref}}. We understand the inconvenience this may cause. We are checking the current status and will share an update when further information is available. | linked application exceeds review target; ESCALATE_TO_REVIEWER |
| T-07 APPLICATION_STATUS empathetic | Hello {{customer_first_name}}, unfortunately, your {{product_name}} application was not approved. {{rejection_reason_label}} You can review the decision through your application dashboard. Please contact us if you require further clarification. | REJECTED, approved reason label; SEND_STATUS_UPDATE |
| T-08 PRODUCT_QUERY concise | Hello {{customer_first_name}}, you can find the available banking products, eligibility requirements and required documents in our product catalogue. Please visit {{portal_link}} to explore these details. | approved link; none |
| T-09 GENERAL formal | Hello {{customer_first_name}}, your concern has been referred to the appropriate team for further review. We will provide an update through this support ticket when additional information becomes available. | escalation actually recorded; none after escalation |
| T-10 FRAUD_SECURITY empathetic | Hello {{customer_first_name}}, we take your security concern seriously. Your request requires specialist review. Please do not share passwords, OTPs, PINs or full card details in this ticket. | fraud/security category; ESCALATE_TO_SENIOR_AGENT if available |
| T-11 GENERAL concise | Hello {{customer_first_name}}, could you please provide a brief description of the issue you are experiencing, including any non-sensitive error message? Please do not include confidential banking information or login credentials. | clarification needed; none |
| T-12 GENERAL formal | Hello {{customer_first_name}}, your support request has been marked as resolved. If you experience another issue or require further assistance, please contact our support team through the portal. | RESOLVED or CLOSED; CLOSE_TICKET if available (no sending on CLOSED) |

For status update outside T-02/T-03/T-07, allow only an approved generic factual status draft using `application_status_label`, with appropriate required facts; don't misuse a template or claim unsupported status. This is a delegated implementation clarification; no new product policy.

### 9.2 Policies
| ID | Rule |
|---|---|
| P-01 | Never guarantee an application's approval or rejection outcome. |
| P-02 | State only configured service targets; never invent deadlines or exact completion dates. |
| P-03 | Never expose full PAN, Aadhaar, account numbers, credentials or internal notes. |
| P-04 | Never request passwords, OTPs, PINs or full card details. |
| P-05 | Explain rejection only using approved customer-facing reason labels. |
| P-06 | Fraud/security tickets require senior-agent handling. |
| P-07 | Acknowledge complaints professionally and follow configured escalation rules. |
| P-08 | Provide supported product facts only; no investment or borrowing recommendations. |
| P-09 | Never recommend or claim an unavailable system action. |
| P-10 | Never disclose another customer's information. |
| P-11 | No customer-facing reply without human confirmation. |
| P-12 | Request uploads only through permitted application workflows. |
| P-13 | Only approved portal link allowed. |
| P-14 | Live provider context is restricted to fictional verified, consented demo data. Redaction is mandatory. |

### 9.3 Placeholder registry
| Placeholder | Source / guard |
|---|---|
| customer_first_name | authorized customer profile |
| application_ref | linked application |
| application_status_label | canonical state label |
| product_name | catalogue |
| ticket_ref | ticket |
| review_timeline_days | configuration, 5 |
| support_signature | configuration, Support team |
| portal_link | configured approved portal origin/path |
| document_type_label | selected permitted current doc type |
| document_status_label | canonical current doc status |
| rejection_reason_label | approved mapping, only rejected application |
| application_submission_date | linked application submitted timestamp |
| pending_info_request_type | approved structured request metadata |
| escalation_status_label | actual escalation record |

No unknown placeholders; bind document-specific placeholders to selected document type, not arbitrary first item. Missing facts invalidate dependent draft. Resolve only for authorized viewing/composer, escape text appropriately. Persist sent human-approved message as normal ticket message, not raw model output. User edits are not automatically trusted: normal API security, demo synthetic-only and credential safety checks still apply.

### 9.4 Nine action contracts
All use current authorization, state and catalog checks; only assigned active agent, lead restriction, explicit confirmation for mutation. `reason_code` from server-owned enum; initial delegated values REVIEW_DELAY, DOCUMENT_REVIEW, CUSTOMER_COMPLAINT, SECURITY_CONCERN, POLICY_CONCERN, OTHER as applicable. No free-text model command execution. Each action may return a UI intent (composer/selector) instead of mutation.

| ID | Parameters | Availability | Effect |
|---|---|---|---|
| REQUEST_DOC_RESUBMISSION | doc_type from required list | linked application, rejected/blocked current doc, replacement or reviewer intervention possible | prepare permitted upload instructions; otherwise create confirmed reviewer escalation/request, never grant upload rights or change application state as agent |
| SEND_STATUS_UPDATE | template_code from eligible templates | linked application, ticket writable | populate composer, no send |
| ESCALATE_TO_REVIEWER | reason_code | application SUBMITTED/UNDER_REVIEW, no equivalent open escalation | create deduped escalation, notify reviewer/pool |
| ESCALATE_TO_SENIOR_AGENT | reason_code | active ticket, not already senior | set escalation level 1, requeue lead-only, preserve SLA |
| CHANGE_PRIORITY | priority LOW/NORMAL/HIGH/URGENT | active, allowed by mandatory category rules | confirmed update, recompute SLA and audit |
| ADD_INTERNAL_NOTE | none from LLM | not CLOSED, agent authorized | open note composer; actual note via normal endpoint |
| LINK_APPLICATION | human-selected application ID; no LLM ID needed | active unlinked ticket, eligible own customer app exists | open selector, then authorized confirmed link |
| FLAG_COMPLIANCE_RISK | reason_code | active, no equivalent unresolved flag | persist flag, notify authorized senior support |
| CLOSE_TICKET | none | RESOLVED | confirmed close, audit |

Availability computation returns reason for every unavailable action. For escalation through document resubmission, permit only if a legitimate reviewer escalation is possible; otherwise mark unavailable. Paired reply must not imply completed mutation unless server state confirms it. Recompute availability after action execution. Customer/manual closing rules remain separate from AI close recommendation guard.

## 10. Synthetic seed, evaluation and demo

Seed targets: 1 Admin, 3 agents (one lead), 2 reviewers, 20 customers, 35 applications, 30 tickets, 120 messages, 80 sample documents, 4 products. Counts may adjust without scope change. Cover every state/category/priority, SLA scenarios, clean/blocked/rejected samples. Deterministic idempotent seed; separate evaluation fixtures from ordinary seed where necessary. Never use actual identities or credentials; sample IDs explicitly fictional and format-compatible where necessary, controlled email sink. Seed MFA setup securely; no hardcoded public secrets.

The golden set contains 31 English cases. It includes the original 30 application, KYC, product, profile, complaint, technical, security, instruction-injection and PII cases plus a repayment question about an approved loan. Include varied sentiment, missing facts, stale or unavailable actions, and linked and unlinked applications. Each case defines context, expected sentiment, required summary facts, acceptable and forbidden actions, and reply constraints. Run offline redaction and validation tests in CI. Run live model evaluation on demand and record JSON validity before and after retry, validation pass rate, action precision and availability, sentiment agreement, manually reviewed relevance, latency, token use, model and prompt versions, and actual failures. Evaluate 2–3 free candidates within their quotas and report denominators, partial results and unavailable cases. The acceptance targets are zero planted PII leaks, unauthorized executions or surviving invalid actions, at least 95% structured validity after retry, 85% sentiment agreement, 90% factual summaries, 85% acceptable replies, and 85% relevant actions. If results miss the targets, revise prompts and validation or evaluate other free models, and report the unmet criteria. [Golden cases](../evaluation/golden-tickets.json)

Demo journey: restricted evaluator registers synthetic customer and completes profile → credit card draft → uploads sample KYC → scan clean → submit → reviewer claims, rejects one doc and requests replacement → customer receives update and opens ticket → agent claims and runs live AI (all four features) → edits/sends reply and confirms appropriate action → customer replaces doc and resubmits → reviewer verifies all current mandatory docs and approves → customer receives approval notification and timeline. Also show seeded rejected application, role separation, internal note isolation, MFA, audit, and AI unavailable/partial behavior as time permits. Demonstrate mock only with explicit label.

## 11. Implementation plan and completion gates

The repository contains `BankingPortal.sln`, `backend/src/Banking.Api` with the domain modules and migrations, `backend/tests`, `frontend`, versioned `prompts`, `evaluation`, `infrastructure/local`, and `.github/workflows`. Practice documents are under `frontend/public/demo-documents`. Compose loads local settings using the checked-in `.env.example` template and a private `.env`.

This guide defines the requirements. The [README](../README.md#project-documentation) links to implementation, security, evaluation and walkthrough documentation. The migrations and development OpenAPI document describe the implemented persistence and API contracts.

| Phase | Deliverables | Gate |
|---|---|---|
| 0 Design freeze | This baseline, owner approvals | complete design; verification tasks tracked |
| 1 Foundation | repo, SDK/package pinning, compose, PostgreSQL migrations, React, CI, logging, health | clean checkout starts, health ready, tests/lint run |
| 2 Identity/security | registration, email, login, cookie/CSRF/MFA, sessions, staff invites, Admin, audit | auth lifecycle, MFA enforcement, RBAC, deactivation, rate limiting |
| 3 Customer/products | profile, seed four products, schema-driven forms, customer layout | profile validation, catalogue and form integration |
| 4 Applications/KYC | draft, submit, snapshot, upload/scan/storage, history | clean/blocked/oversize/invalid, immutable scan, duplicate/concurrency checks |
| 5 Reviewer | claim/release, view audit, verify/reject, request/resubmit, decisions | approval gate, state checks, ownership, step-up, replacement |
| 6 Notifications/jobs | outbox, email, polling, retries, reminders/expiry | atomic events, dedupe, retry, clock tests; introduce needed outbox earlier for auth/scan |
| 7 Ticketing | customer/agent pages, queues, messaging, notes, priority/SLA/escalation | lifecycle, claim race, active cap, lead routing, pause/resume, hidden notes |
| 8 AI foundation | context, redactor, catalog, seeds, prompts, schema, validator, Mock | offline redaction, validator, injection, action guard, cache/partial failure tests |
| 9 Live AI | Free provider adapters, benchmark, panel, feedback | real live request, reports, quota/timeouts, human confirmation |
| 10 Hardening | critical integrations, seed/demo, ASVS self-check, dependencies | complete customer/reviewer/agent journeys, no critical unresolved security defects |
| 11 AWS | cost/eligibility check, deploy HTTPS, secure config, docs, demo | live restricted AWS URL, smoke tests, actual email or explicitly documented limitation, cleanup plan |

Lean test suite: table-driven application/document/ticket transitions and RBAC matrix; auth registration/login/MFA/rotation/revocation; concurrent claims/double submit; KYC upload smoke including invalid/oversized/malware and replacement; notification idempotency/retry; SLA timing/priority/reopen; internal note isolation; redaction planted PII and unavailable redactor; validator each rule and partial failure; malicious ticket instructions, invalid action execution, stale analysis, provider unavailable/timeout/quota; one complete end-to-end path. Use xUnit and Testcontainers where compatible; no arbitrary coverage target. CI dotnet/npm build/test/lint and secret/dependency scans, no live model call in CI. Maintain runnable phases; log test commands and results.

### Definition of done
- All five customer assessment features work, including approval AND rejection notifications and tracking.
- Reviewer/admin/agent capabilities and role boundaries function; ticket system supports AI workflow.
- A live free provider returns summary, sentiment, drafts and next actions, with redaction, validation, safe actions and explicit human confirmation. Report evaluation and limitations.
- Professional responsive UI with all required screens, synthetic seeded scenarios, sample accounts and docs.
- Critical security tests pass; no unresolved critical flaws; no unsupported certification claim.
- Reproducible local setup, migrations, seed, test/evaluation commands and configuration documentation.
- Live restricted HTTPS AWS deployment verified, resource cost and cleanup recorded; real data prohibited.
- README includes scope, architecture, stack, screenshots/demo steps, actual deployment URL, setup, tests/results, known limitations, free provider quota risk, future Bedrock and multilingual, no real banking or financial processing.

## 12. AWS deployment and verification tasks

Deploy last, with the app on AWS and an eligible free assistant provider. Candidate architecture includes low-cost compute with an HTTPS reverse proxy, same-origin SPA and API, PostgreSQL, private S3 quarantine and KYC storage, SES subject to verification, ClamAV and Presidio. Confirm sizing, service compatibility, credits and costs before selecting a deployment strategy. Deploy with least-privilege IAM, private database and service networking, restricted security groups, TLS, encrypted storage, private secrets, controlled migrations, a backup and restore smoke test, health checks and budget alerts. Obtain owner approval before provisioning billable resources. Any GitHub Actions deployment uses secure credentials.

Verify AWS account credits and expiry, service eligibility, SSM and KMS costs, SES sender and recipients, instance size, domain and TLS, and hosted storage, scanning and redaction behavior. Verify the deployed provider's free model, structured-output support, quota and retention controls and run the golden benchmark. Use private configuration and obtain AWS access securely at the relevant phase. Any future use of real customer data requires a separate security and regulatory review.

Document the actual deployment URL and verification results after AWS acceptance. Disclose the restricted demo scope, fictional data and the transfer of minimized, redacted context to the selected external provider in live mode.

## 13. Decision traceability and supersession

Sources: original *Digital Banking Portal and Agent AI Assistant Design Document*, v1.1 (sections 1–16); original *Part B AI Support Assistant, Design Document*, v0.1 (sections 1–13); owner approvals in conversation on 8 December 2026, first eight and final nine groups. This document is a synthesis, not a verbatim reproduction. Older decisions remain valid only in their consolidated form here.

| Decision group | Final location / effect |
|---|---|
| D-01–D-09 | §§1,7,8: roles, modular monolith, ticketing, agent-only AI, one structured call, private storage, AWS local-first, notifications, nonautonomous |
| D-10–D-20 | §§1,6,8,9: redaction revised, catalog/playbook, rate limiting revised, Identity/Postgres/React, annotated catalog, application KYC, adapters/outbox, ClamAV/Presidio |
| D-21–D-31 | §§1–3,6,8,9,12: state separation, four products, staff invites, AWS OpenRouter, outputs/templates/validators, India, encryption/consent, no e-KYC/mobile OTP |
| D-32–D-43 | §§3,7,8: transaction notifications, security email exception, queues, coded rejection, ticket lifecycle/priority/SLA, no attachments, expanded cache, escalation/jobs/polling |
| D-44–D-58 | §§5,6,8: same origin, sessions, lockout, MFA, step-up, RBAC, role/data restrictions, upload, BLOCKED, encryption, audit/logging, prompt injection and ASVS |
| D-59–D-73 | §§1–5,7–11: info requests, replacement cap/SUPERSEDED, one active app, eligibility, expiry, release, DTO, seed playbook, support identity, UTC/IST, lean tests, UI, OpenRouter, companion merged |
| D-74–D-79 | §§2–3: verified approval gate, document versions, requested fields/resubmit, release, snapshots, approved-products proxy |
| D-80–D-86 | §§3–4,8–9: contextual stale detection, SLA cycles, staff requeue, active cap, fraud lead, concurrency, compliance flags |
| D-87–D-98 | §§5–8: basic rate limiting, restricted synthetic demo, immutable scanning, revocation, MFA gate, serialized audit, email exceptions, refresh concurrency, persisted keys, note isolation, queue redaction, CSRF/cleanup/retention |
| D-99–D-105 | §§1,5,10–12: OpenAPI, vertical slices, delegated minor choices, AWS/OpenRouter, Bedrock future, critical tests, consolidated documentation |
| B-01–B-11 | §§8–10: adapter, synthetic/redaction, schema, prompts, placeholders, partial validator, seeded playbook, evaluation, output caps, English |
| B-12–B-23 | §§8–10: free only, no sensitive rehydration, placeholders stored, partial failure, typed authorized actions, no unrestricted notes, expanded cache, sentiment rubric, failure isolation, benchmark, multilingual deferred, evaluation targets |
| Final business approvals 1–9 | §§2–3,8–11: exact product/profile policies, lifecycle/rejection codes, 12 templates, 14 policies, registry/rubric, nine actions, output/failure limits, seed/evaluation/demo, guide |

Explicitly superseded: Cognito, SQS, Ollama, Bedrock for MVP, paid model option, GuardDuty/Comprehend, deferred basic rate limiting, automatic sentiment-driven priority, two-layer/reversible sensitive rehydration, persisted rehydrated LLM output, message-only cache, unrestricted internal notes in context, Hindi/Hinglish MVP, original incomplete rejection codes, earlier draft phase plan. Do not resurrect these in implementation.

### Delegated engineering clarifications in this consolidation
Storage CORS distinct from same-origin API; partial indexes and session/SLA support tables; safe reassignment for deactivated reviewer with pending request; current document attempt persistence and clean draft replacement history; five-minute initial configurable cache TTL; delegated action reason-code defaults; generic status draft when no specific template matches; restrictive demo provenance checks; suggested endpoint paths and info-reminder notification defaults. These clarify technical ambiguities while preserving approved scope. Builder may refine them if justified and documented; material policy or permission changes require owner approval. Exact EF migrations, OpenAPI DTOs, prompt files, test fixtures and infrastructure code are implementation outputs, not claimed to exist. No external pricing, service compatibility or compliance verification has been performed as part of this consolidation.
