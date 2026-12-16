# Assistant pipeline verification, 16 December 2026

Ticket TKT-2026-000005 in the running guided portal returned **Approved** application context, **Positive** sentiment and no suggested workflow action. The agent's prepared reply acknowledged the approved Personal loan application and directed the customer to the loan agreement for the terms and conditions of late repayment. The draft was prepared without sending a message.

The offline benchmark ran all 31 synthetic cases through Presidio and the production validation path. All 31 analyses were ready. Sentiment matched the case labels in 31/31, summaries contained the expected terms in 30/31, template codes matched in 31/31 and suggested actions matched the relevance key in 21/22. There were zero detected planted identifiers and zero forbidden actions. The prior cases C04 and C02 still account for the summary and action mismatches described in the previous report.

The authenticated assistant API suite verified ticket assignment, use of cached results, stale analysis rejection, action confirmation, draft preparation, and manual operation while redaction was unavailable. Backend tests also checked that long public transcripts retain the masked latest question and a bounded earlier excerpt.

## OpenRouter

The public registry listed `z-ai/glm-5.3:free` on `decart/fp4` with zero pricing, the required structured-output capability and `safety_retention: false`. The portal adapter verified the route, reserved quota and dispatched an actual completion for P04 in the isolated Docker project. OpenRouter responded with HTTP 429. The portal reported `OPENROUTER_QUOTA`. This establishes dispatch and failure handling. A returned model completion, its sentiment quality and the full live benchmark remain unverified.

The guided portal stayed in Mock during that early route check. The later free-form workflow removed the exact approved-conversation restriction within the verified, consented test workspace.

The catalogue contains published application information. It has no authoritative individual loan agreement or servicing feed. Late-payment penalties, grace periods and repayment schedules therefore remain outside the assistant's answer scope. Private reviewer notes stay outside the model context as specified. [Assistant design](../../docs/05-AI-Assistant.md) · [Previous evaluation](2026-12-15-assistant.md)

## Free-form live workflow, prompt v9

The authenticated live acceptance test created a custom subject, sent an edited public agent reply, and added a customer follow-up asking for personal contact. The portal reserved quota and dispatched the case to `z-ai/glm-5.3:free` on `decart/fp4`. The endpoint returned HTTP 429, and the analysis reported `OPENROUTER_QUOTA`. The live test could verify dispatch and failure handling. A live model draft and its quality remain unverified.

A provider-capture regression verified that custom public text reaches the user-context payload, while a pasted OTP, an email in public reviewer instructions, and the application identifier stay out of the request. The same test verified that an eligible original draft renders for review and that an unavailable close action and unsafe reply are discarded. All 162 backend tests passed, along with frontend lint, production build, five frontend tests, and the isolated mock acceptance suite.

## Successful live Groq checks

The authenticated free-form scenario with an edited staff reply and a customer asking for private contact passed against Groq's `openai/gpt-oss-20b`. It returned a ready analysis with neutral sentiment, one editable reply directing the customer back to the portal, and zero actions. The run used 3,539 input tokens and 297 output tokens. The reply opened in the composer for review.

The approved personal-loan case P04 also returned a ready analysis on its first attempt. Its positive sentiment, description of the recorded approval, and guidance to consult the loan agreement matched the scenario. It generated an original reply and zero actions. This used 3,659 input tokens and 339 output tokens. The original template-code scoring key cannot assess the wording of that custom draft. Two successful cases verify live integration and leave the full Groq benchmark open.

At this checkpoint, 165 backend tests and five frontend tests passed. The local guided demo switched to Groq using the configured free account.

## Reply validation follow-up, prompt v10

An affected existing ticket was analyzed again with Groq. Its original draft was filtered, and the validated status-update action supplied the same approved reply under **Replies** and **Actions**. The agent prepared it without sending. The targeted security case S02 returned a ready original draft containing protective wording about verification codes. The follow-up regression suite passed 175 backend tests and five frontend tests.

These live checks establish provider integration and the checked scenarios. A complete 31-case Groq run and manually scored live reply and action relevance remain open.

## Deployment provider checks

The normal support ticket smoke test passed with Groq `openai/gpt-oss-20b` while Gemini fallback was enabled. It exercised role scope, redaction, the latest public follow-up, cache reuse, and editable draft preparation. The isolated API logged zero Gemini fallbacks.

The opt-in Gemini harness simulated a Groq HTTP 429 and made one real request to `gemini-3.1-flash-lite` on the confirmed Free project. It received a summary and usable draft through the existing validator and verified the response model and reported token usage. Automated checks also covered malformed primary output, the three-call maximum, cancellation, missing eligibility, redaction failure and both providers unavailable. These checks cover the local routing and validation paths. Hosted verification and the complete live benchmark remain open.
