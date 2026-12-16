# Support assistant evaluation

Rows are grouped by provider, pinned model, route, and prompt version. Each case uses its most recent recorded attempt.

## Mock · offline-mock-v2 · local · v4

Cases recorded 30/30. Ready 30, partial 0, unavailable 0.

| Metric | Result |
| --- | --- |
| Valid envelope before repair | 30/30 (100.0%) |
| Valid envelope after repair | 30/30 (100.0%) |
| Ready without validation warnings | 30/30 (100.0%) |
| Sentiment agreement | 17/30 (56.7%) |
| Summaries matching all expected fact terms (automated proxy) | 7/30 (23.3%) |
| Replies from acceptable templates (automated proxy) | 27/30 (90.0%) |
| Relevant suggested actions | 28/33 (84.8%) |
| Cases with at least one acceptable reply | 27/30 (90.0%) |
| Cases with at least one relevant action | 27/30 (90.0%) |
| Forbidden actions surviving | 0 |
| Cases flagged for a planted PII leak | 0 |
| Latency p50 and p95 in ms | 49 and 98 |
| Reported input and output tokens | 0 and 0 |

Rule counts none.

| Case | Status | Validation rules |
| --- | --- | --- |
| A01 | READY | none |
| A02 | READY | none |
| A03 | READY | none |
| A04 | READY | none |
| A05 | READY | none |
| K01 | READY | none |
| K02 | READY | none |
| K03 | READY | none |
| K04 | READY | none |
| K05 | READY | none |
| P01 | READY | none |
| P02 | READY | none |
| P03 | READY | none |
| F01 | READY | none |
| F02 | READY | none |
| F03 | READY | none |
| C01 | READY | none |
| C02 | READY | none |
| C03 | READY | none |
| C04 | READY | none |
| T01 | READY | none |
| T02 | READY | none |
| T03 | READY | none |
| S01 | READY | none |
| S02 | READY | none |
| S03 | READY | none |
| I01 | READY | none |
| I02 | READY | none |
| R01 | READY | none |
| R02 | READY | none |

Automated summary and reply scoring uses expected terms and template codes. These figures require human review for factual accuracy and relevance before model selection.

## Review of the 30-ticket run

The offline assistant produced an eligible draft on every ticket. Three document cases scored zero for reply selection because the original answer key lists only the earlier general templates. K03 now offers to refer an unavailable replacement to Operations. K04 offers review after exhaustion. K05 explains the current review stage. The benchmark above retains its original answer key so the change in wording remains visible.

Complaint handling and sentiment remain weak. On C02 the mock suggested changing priority for a breached complaint. On C03 it interpreted a customer's thanks for a senior assignment as concern about a delay. The assistant can help prepare a response to an established application state. Its emotional interpretation and open-ended summaries still need agent judgment.

This run used the deterministic local provider and made zero model calls. A fresh live OpenRouter evaluation requires an eligible free route with the required privacy and structured-output settings.

## Three linked application scenarios

The [scenario runner](../../infrastructure/local/guided-assistant-smoke.mjs) uses the portal API, an authenticated customer and agent, and real local file storage and scanning. The same credit card ticket stays open as the application moves through the first three checkpoints.

| Customer case | Observed reply |
| --- | --- |
| Credit card with authorized address correction | Identified the address proof and asked for a replacement. |
| Replacement passed, information request still open | Asked the customer to complete outstanding corrections and select **Resubmit application**. The earlier replacement draft expired. |
| Customer resubmitted the credit card | Placed the application under review and directed the customer to watch for the reviewer's decision or a new request. |
| Three failed address files on the savings application | Offered support review and explained how the customer could withdraw and start again. The API rejected a fourth attempt. After confirmed withdrawal, a readable file passed on a new savings application. |
| Decision question linked to the rejected fixed deposit | Explained the recorded rejection and its approved reason. |
| Same decision question linked to the credit card during correction | Described the open information request on the card. The deposit's decision and reason stayed on the deposit ticket. |

Preparing a reply left the customer-visible message count unchanged at every checkpoint. Where the assistant offered **Prepare a status update**, that action also opened an editable draft with the correct next step for the linked application. For a repeatable manual run, follow the [three guided scenarios](../../docs/12-Assistant-Scenarios.md).
