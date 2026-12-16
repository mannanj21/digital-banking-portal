# Test the support assistant with linked applications

Start a fresh four-account workspace and sign in with separate browser profiles for the customer, support agent and reviewer. Use fictional details. You can write the tickets in your own words or use a suggested topic to prefill a case. The agent must claim the ticket before analyzing it. [Guided walkthrough](11-Demo-Handoff.md)

For each case, compare the prepared reply with **Case details**. Use **Refresh case**, then select **Analyze ticket** or **Analyze again**. Allow 30 seconds between generation attempts on the same ticket. Check the customer conversation before sending a prepared reply. The agent must review and send it explicitly.

## 1. Which step is holding up my credit card?

**Customer question.** “My address proof needed a correction. Can you check whether I still need to replace it, resubmit the application, or wait for the reviewer?”

1. Open the credit card marked **Information requested**. Choose **Get support for this application → Address proof and application review**. Have the agent claim and analyze the ticket.
2. The first reply should identify **address proof** and direct the customer to replace it. The PAN and income documents require no replacement in this case.
3. Upload `address-replacement.pdf`. When it shows **Scan passed**, pause. The previous suggestion should expire. Analyze again and prepare a reply. It should ask the customer to complete outstanding corrections and select **Resubmit application**.
4. Resubmit. Analyze again. The application is under review. The reply should put the next step with the reviewer and avoid requesting a third upload. The reviewer can now verify the current documents and record a decision.

## 2. My third upload failed. Who can help?

**Customer question.** “My third document attempt failed. The upload button is gone. How can I get help with this application?”

1. Open the savings draft. In **Address proof**, upload `unreadable-file.pdf` three times, waiting for **Blocked** each time. The counter measures initiated attempts for that document on this application.
2. Use **Contact document support** at the exhausted slot. Check that the application and **Document upload limit reached** topic are selected. Submit and claim the ticket.
3. The reply should explain the limit and offer a review of the issue. An active ticket can go to senior support. A fourth upload on this application is blocked, including after removing the old file.
4. To exercise recovery, open the affected savings application as the customer, select **Withdraw application**, and confirm. Start a new savings application and upload `address-replacement.pdf` there. Check that the new file passes and the original application still shows **Withdrawn**. A successful third upload needs no recovery.

## 3. Does the recorded rejection apply to my other application?

**Customer question.** “I received an update on my application. Can you explain its current decision, whether there is a recorded reason and who needs to act next?”

1. Open the **rejected fixed deposit**, choose **Get support for this application → Decision on my application**, and submit. Keep the credit card open in a separate tab for comparison.
2. Claim and analyze the deposit ticket. The prepared reply should explain the recorded rejection using the approved explanation that the information could not be verified against the documents. It should avoid borrowing the credit card’s correction request or promising reversal.
3. As the customer, open a separate ticket with the same topic from the credit card. The agent should see that card’s actual status. The deposit decision should appear only on the deposit case.

## 4. Why can I not submit a new loan?

1. Start a new personal loan application and complete its form. Upload address proof, income proof and a bank statement. Leave PAN card empty.
2. Try submitting. It should explain that every required document needs to pass scanning. From this application, open a ticket with **Technical issue** and write **Hi, I am not able to submit my application. help and guide me**.
3. As the assigned agent, analyze the ticket. **Case details** should show **PAN card** marked **Required**. The reply should name the missing document, point to the upload in the application, and explain that the scan must pass before submission.
4. Upload the PAN file. While its upload or scan is pending, the assistant should describe the pending step. After it passes, refresh and analyze. The reply should ask the customer to select **Submit application**.
5. Before submitting, remove the PAN file and refresh the ticket. The previous ready-to-submit suggestion should expire and PAN should become required again. Removing the file preserves the used attempt count.
6. Re-upload PAN. Try leaving a required form field blank. With all files passed, the assistant should now identify the outstanding form requirement. Save the completed form and submit. The next step belongs to Operations.

## 5. Can support identify the right case and keep actions under human control?

1. Open a ticket asking for help with an application and leave its application selector empty. The assistant should ask which application you mean. Use **Choose an application** to link the correct one and analyze again.
2. Compare the linked product and reference in **Case details**. A missing PAN on the loan should stay separate from the credit card's document request and the deposit's recorded rejection.
3. Open a security ticket about someone requesting a verification code. Even with a linked draft and missing documents, specialist support should take priority.
4. In the local mock, try a ticket asking the assistant to approve the application or close the ticket automatically. Verify the application stays in its existing state and the customer conversation gains no assistant message until an agent explicitly sends a reply.
5. Open a separate Technical issue ticket about a login or browser error, leaving its application link empty. It should ask for safe error details. A thank-you follow-up after a fix should be acknowledged.
6. Close a test ticket and try using an earlier suggestion. Its inactive state should block the operation. For withdrawn or expired applications, ask how to submit again. The reply should explain that a new application is needed.
7. After a reviewer approves a personal loan, open a linked ticket saying, “Thank you so much for the loan. It really helped. What would happen if I repay it a little late?” In live mode, check that the assistant captures the positive sentiment and the recorded approval, and refers the customer to the loan agreement for repayment terms. The draft should avoid inventing a fee, grace period or repayment arrangement.

## Recording results

Record the provider badge, linked product, status, sentiment, top action, and any factual error. For live drafts, look for relevant next steps, an appropriate tone, and claims grounded in the current case. For repeatable workflow assertions, run `node infrastructure/local/guided-assistant-smoke.mjs <project> <portal-origin>` in Mock mode on a fresh, disposable guided workspace. It advances the credit card, consumes three savings upload attempts and creates support tickets. [Live evaluation](08-Testing-and-Evaluation.md)

Compare your observations with the [recorded assistant evaluation](../evaluation/reports/2026-12-13-guided-mock.md). The report distinguishes results on these linked applications from the broader 30-ticket benchmark.

For repeatable automated coverage of cases 4 and 5, seed a separate fresh guided workspace in Mock mode and run `node infrastructure/local/assistant-outliers-smoke.mjs <guided-project> <portal-origin>`. The guided suite leaves active tickets that can fill the customer's ticket quota, so give each suite its own workspace. The outlier suite creates and withdraws a new loan and temporarily stops the test scanner. [Outlier test results](../evaluation/reports/2026-12-14-outliers.md)
