# Offline assistant evaluation, 15 December 2026

The local Docker run used `offline-mock-v6`, real Presidio redaction and the portal's output validator. All 30 existing golden tickets produced a ready analysis on the first attempt. The questions, expected sentiments, accepted template codes and action keys were unchanged. The evaluator now loads the same cross-category application templates as the ticket endpoint. These are regression cases used during development. They do not measure performance on unseen conversations or a live OpenRouter route.

| Measure | Previous offline version | This run |
| --- | --- | --- |
| Sentiment agrees with the case label | 29/30 | 30/30 |
| Summary includes all expected terms | 5/30 | 29/30 |
| Suggested replies use an accepted template | 30/30 | 30/30 |
| Suggested actions match the relevance key | 30/33 | 21/22 |
| Cases with at least one relevant catalog action | 29/30 | 19/30 |
| Forbidden actions or planted identifiers detected | 0 | 0 |

Eleven cases produced a reply with no catalog action. For example, a customer asking where to find product requirements can receive the catalogue guidance directly. In C02 the assistant correctly suggested senior review and also suggested raising priority after a recorded missed service target. The second suggestion is outside the case's relevance key. In C04 the summary described the delayed review but omitted the existing escalation. The case did not suggest a duplicate reviewer referral.

## Checks beyond the golden set

- The English-language regression cases cover direct criticism, mixed courtesy and frustration, a subject expressing dissatisfaction, negation, a factual question in capitals, and a customer reporting recovery. Agent wording is excluded when assessing customer sentiment.
- Linked-draft tests retain the missing PAN instruction when a customer demands approval. A sign-in issue, a report of credential solicitation, and a request about another person's application receive guidance specific to those requests even when the ticket links to the draft.
- The local ticket API suite checked supervisor requests, credential solicitation outside the security category, third-party account questions and refund demands. It prepared editable replies and verified assignment, action confirmation, stale-result rejection and fail-closed redaction.
- In the guided credit-card journey, the customer followed a replacement instruction and wrote “I am fed up with this.” The next analysis classified the turn as negative and worsening. It acknowledged the frustration and prepared **Resubmit application** guidance after the scan passed. After resubmission it explained **Under review**. Both the draft and status-update action followed the new state. The earlier replacement draft was rejected as stale.

The summary metric checks expected terms. Template and action scores check codes. None measure every nuance of an agent's reply. The offline assistant uses deterministic English rules and can miss unfamiliar idioms, indirect requests or sarcasm. No external model was called.

See the [previous evaluation](2026-12-14-mock.md), [golden cases](../golden-tickets.json) and [manual application walkthrough](../../docs/12-Assistant-Scenarios.md).
