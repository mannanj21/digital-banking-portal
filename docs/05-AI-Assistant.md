# Support assistant

## Try the assistant

Write a support ticket in your own words using fictional details. The optional sample selector can prefill a scenario. As a support agent, claim the ticket, open **Support assistant** and select **Analyze ticket**. The panel identifies the configured provider. A validated draft opens in the editable reply composer. The agent sends it through the regular ticket form.

## Context and authorization

The assistant checks current agent access, active ticket state, and that the customer is a verified `.test` account with training consent. `BANKING_ASSISTANT_PROVIDER=Groq` or `OpenRouter` analyzes free-form subjects, public conversations, and follow-ups. `Mock` selects the local test implementation. Older configurations using `Hybrid` select OpenRouter. If the configured provider is unavailable, the agent can continue manually.

Groq uses `openai/gpt-oss-20b` with strict JSON output. Set `GROQ_API_KEY` in the ignored local `.env` and set `GROQ_ZERO_DATA_RETENTION=true` after enabling Zero Data Retention in the account that owns the key. The local flag records that operator setup. Use the free plan and keep the portal's evaluation data fictional. [Groq Data Controls](https://console.groq.com/settings/data-controls) · [Groq Structured Outputs](https://console.groq.com/docs/structured-outputs)

The selected public conversation is masked before the provider context is built. The assistant keeps at most the latest 20 public turns, subject to a 12,000-byte budget measured after JSON encoding. On overflow it preserves the latest customer request and includes short redacted excerpts from omitted turns and the opening message when available. The earlier context is extractive and can omit details. There is one normal completion for summary, sentiment, notes, replies and actions. One additional call can repair a malformed envelope or replace a missing usable live reply. A separate 32,000-character cap applies to the prompt.

The model receives structured application status and recent transitions, the approved rejection code, requested fields and document types, submission blockers, file-check status, and the typed catalog of agent actions. Public reviewer correction instructions are masked and treated as untrusted text. Reviewer and support internal notes, reviewer identities, raw profile and form values, document bytes and record identifiers stay inside the portal. Trusted prompt examples show how to handle topic changes, support limitations, and sentiment. The live model decides which parts of the case are relevant. The server independently validates actions and drafts before the agent sees or uses them.

Presidio runs inside the Compose network. The image is pinned to release 2.2.366 by digest. Indian identity and payment patterns are handled by the portal's regular expressions before Presidio runs its named-entity recognizers. Unavailable redaction prevents analysis. [Presidio analyzer package](https://github.com/data-privacy-stack/presidio/pkgs/container/presidio-analyzer)

## Validation and use

- The live model can select a fact-checked template or write an original draft. Original drafts are screened for personal information, contacts, links, numerical claims, and common prohibited commitments. Security reminders and numbered steps are allowed. The agent reviews wording and factual accuracy before sending. [Live prompt](../prompts/v9/system.md) · [Reply instructions](../prompts/v10/output-rules.md) · [Examples](../prompts/v9/examples.md)
- The validator checks replies and actions independently. If the live response has no usable draft but contains a validated status-update action, **Replies** shows the same approved template that **Prepare draft** would open. Otherwise the assistant can ask for a fresh draft once, while keeping the original validated case brief and actions.
- Analyses store validated output with unresolved placeholders, rule codes and version metadata. The raw prompt, provider output and redaction map stay transient.
- Assignment, ticket state, current facts and the analysis version are rechecked before drafts or actions can be used. Cache entries last five minutes by default. The assistant limits generation attempts to one per ticket every 30 seconds and 40 per agent per UTC day. A database lease prevents concurrent generations for the same ticket.
- Action suggestions are limited to the nine catalog entries. Preparatory actions open an existing composer or application selector. Mutations require explicit confirmation and use normal ticket workflows. The AI close rule applies to resolved tickets, while analysis requests remain limited to active tickets. Staff can close resolved tickets from the normal ticket controls.

The isolated assistant acceptance suite uses Mock and real Presidio, then stops Presidio to verify that analysis fails closed while manual replies remain available. The same suite can exercise a configured live provider. [Acceptance suites and live evaluation](08-Testing-and-Evaluation.md)

## Submission guidance

The Applications module builds a full required-document checklist, including absent files and the retained attempt counts of removed files. It computes submission blockers using the existing form validator, profile checks, product age requirement, document status and correction request baselines. The support view and assistant share this read model. Only safe blocker codes and instructions enter the provider context. Application form values, identity values and document contents stay outside it.

Run `node infrastructure/local/assistant-outliers-smoke.mjs <guided-project> <portal-origin>` on a disposable seeded workspace. This suite tests freely written Technical issue tickets through missing PAN, incomplete upload, scanning, readiness, removal, incomplete form, missing application link, security concerns, untrusted instructions and withdrawal. It temporarily stops that workspace's ClamAV service and restores it.

The offline assistant scores the latest customer's wording and compares it with the previous customer turn. A short factual opening message can take its tone from the subject. A complaint can warrant an empathetic reply while the correct action is still to resubmit an application, wait for review, or simply reply. An explicit request for a supervisor can suggest a referral when available. A missed service target can justify a priority change. An angry tone alone is insufficient.

For a quick check, open a Technical issue ticket with “Thanks, but this is ridiculous. I want a supervisor.” Expect negative sentiment and a suggested senior-support referral on an eligible ticket. Try “Can I check tomorrow? Thanks.” in a separate ticket to check that a polite question stays neutral. The offline classifier uses English wording rules and can miss unfamiliar phrasing or sarcasm. See the [evaluation and remaining limitations](../evaluation/reports/2026-12-15-assistant.md).
