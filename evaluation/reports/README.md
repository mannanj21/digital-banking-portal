# Assistant evaluation reports

Each report records the provider, workflow or dataset used at that checkpoint. The [testing guide](../../docs/08-Testing-and-Evaluation.md) explains how to reproduce checks and score results, and the [golden set](../golden-tickets.json) contains 31 cases.

| Date | Report | Evidence |
| --- | --- | --- |
| 16 Dec 2026 | [Assistant pipeline and Groq checks](2026-12-16-assistant.md) | 31-case offline benchmark, targeted live checks, and v10 reply validation follow-up |
| 15 Dec 2026 | [Assistant regression](2026-12-15-assistant.md) | Offline sentiment and reply regression |
| 14 Dec 2026 | [Application outliers](2026-12-14-outliers.md) · [Mock benchmark](2026-12-14-mock.md) | Application blockers, stale suggestions, and original and expanded reply-key scores |
| 13 Dec 2026 | [Guided mock journeys](2026-12-13-guided-mock.md) | Seeded application and support cases |
| 9 Dec 2026 | [OpenRouter baseline](2026-12-09-openrouter.md) | Historical free-route results, relevance gaps and retention constraints |

The full live benchmark remains open. A result from Mock measures deterministic workflow and validator behavior. The targeted Groq cases show how the live provider behaved on the cases exercised.
