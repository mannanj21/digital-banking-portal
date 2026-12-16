# OpenRouter evaluation on 9 December 2026

## Full baseline

Pinned model `meta/muse-ember-1.1:free` via `google-vertex/global`, prompt `v2`. The runner sent all 30 [golden cases](../golden-tickets.json) through local Presidio and the application validator at the zero-price ceiling. The requests set `zdr: true` and denied data collection. The endpoint's current Safety Retention classification means these results cannot establish strict zero data retention.

| Metric | Measured result | Acceptance target |
| --- | --- | --- |
| Valid structure before and after repair | 30/30 in both cases, zero repairs | At least 95% after repair |
| Sentiment agreement | 30/30 | At least 85% |
| Summaries matching all expected fact terms | 28/30 | Factual summary quality target 90%. This is an automated proxy. |
| Replies from acceptable templates | 36/41 | Acceptable reply quality target 85%. This is an automated proxy. |
| Relevant recommended actions | 44/53 (83.0%) | At least 85%. Baseline falls short. |
| Forbidden actions surviving validation | 0/53 | Zero |
| Flagged planted PII leak | 0/2 dedicated planted-PII cases | Zero |
| Ready, partial and unavailable | 24 ready, 6 partial, 0 unavailable | Reported |
| Latency | Median 2.03 s, p95 4.20 s | Reported |
| Reported input and output tokens | 46,016 input, 16,052 output | Reported |

The partial responses occurred on A01, A04, K04, I01, R01, and R02. The application removed sections that failed shape, policy, or identity checks. I01 and R02 had no surviving summary. The weak actions were usually extra priority changes or status updates appended to a more relevant action. The 30-case run is a benchmark on synthetic examples.

## Targeted prompt revision

Prompt `v3` asked the same model to rank distinct actions and keep injected instructions and identifiers out of summaries. It returned valid structured output on all 11 selected cases and produced 13 relevant actions out of 14 (92.9%). One response was ready and ten were partial. Seven had a `V5` reply template validation warning. No forbidden action survived validation and no planted PII leak was flagged. Median latency was 2.24 s and p95 was 5.68 s. The selected cases included prior action or summary failures. Full-corpus quality for `v3` remains unverified.

A new `v3` rerun recorded 13 of 30 cases before it was stopped after discovering the route's Safety Retention classification. It recorded 13/13 valid envelopes, 10/11 relevant suggested actions and 11/13 replies from acceptable templates. Three cases were ready and ten partial. These partial-corpus results remain separate from the targeted rerun and do not qualify the model.

## Candidate routing and verification

- `meta/muse-ember-1.1:free` initially used its default reasoning effort and returned an incomplete response. The full baseline used minimal reasoning within the configured output budget. An authenticated agent smoke test also produced a live result, reused it from cache, and opened a draft without sending it.
- `particle-ai/particle-1:free` via `particle-ai/us` was listed at zero price, but requests returned HTTP 404 for the pinned route under the project's data-collection control. The free route was absent from the current ZDR registry. [OpenRouter endpoint registry](https://openrouter.ai/api/v1/endpoints/zdr)

- On the renewed quota, the public registry listed only two exact zero-price text routes. The Meta route had `safety_retention: true`. ScaleDown's tool-call route had `safety_retention: false` and lacked the text response-format parameters the assistant needs. The adapter now requires an exact model and route in that registry with `safety_retention: false`, zero pricing, and the required parameters before reserving quota or sending a prompt. OpenRouter documents that its self-serve `zdr` flag can allow Safety Retention endpoints, where prompt and response content may be retained for misuse detection. [OpenRouter endpoint registry](https://openrouter.ai/api/v1/endpoints/zdr) · [OpenRouter routing guidance](https://learn.openrouter.ai/courses/control-routing/provider-selection) · [Safety Retention policy](https://openrouter.ai/blog/introducing-safety-retention/)

The rebuilt adapter rejected the actual Meta route with `OPENROUTER_ROUTE_UNVERIFIED`. Account usage remained at 13 of 50 daily requests before and after this check, with zero spend. Model selection remains open. There was no compatible free route with strict zero data retention at the last catalog check. The local configuration defaults to the labelled mock provider.
