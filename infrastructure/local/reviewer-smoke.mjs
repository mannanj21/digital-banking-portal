import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { randomBytes, randomUUID } from 'node:crypto'
import { setTimeout as pause } from 'node:timers/promises'
import { Client, totp, waitForMailLink } from './acceptance-client.mjs'

const [origin = 'http://localhost:8080', mailpit = 'http://localhost:8025', project] = process.argv.slice(2)
assert.match(origin, /^http:\/\/localhost:\d+$/)
assert.match(mailpit, /^http:\/\/localhost:\d+$/)
const composeProject = project ? ['--project-name', project] : []
function composeOutput(...args) {
  const result = spawnSync('docker', ['compose', ...composeProject, ...args], { encoding: 'utf8', timeout: 15_000 })
  assert.equal(result.status, 0, `Compose ${args[0]} failed`)
  return result.stdout.trim()
}
assert.equal(composeOutput('port', 'api', '8080'), `127.0.0.1:${new URL(origin).port}`)
assert.equal(composeOutput('port', 'mailpit', '8025'), `127.0.0.1:${new URL(mailpit).port}`)
assert.equal(composeOutput('exec', '-T', 'api', 'printenv', 'Assistant__Provider'), 'Mock')
const run = randomBytes(5).toString('hex')
const openClient = () => new Client(origin, undefined, { retryLimited: true })
const emailFor = (role) => `${role}-${run}@banking.test`
const password = () => `Violet-delta-${randomBytes(16).toString('hex')}`
const adminEmail = emailFor('review-admin')
const adminPassword = password()
const seed = spawnSync('docker', ['compose', ...composeProject,
  'run', '--rm', '--no-deps', '-e', 'Admin__Email', '-e', 'Admin__Password', 'api', '--seed-admin'],
{ stdio: 'inherit', env: { ...process.env, Admin__Email: adminEmail, Admin__Password: adminPassword } })
assert.equal(seed.status, 0, 'Bootstrap a synthetic administrator in an isolated acceptance database')

async function enroll(client) {
  const { secret } = await client.post('/auth/mfa/setup', 200)
  const code = totp(secret)
  assert.equal((await client.post('/auth/mfa/verify', 200, { code })).status, 'authenticated')
  return { secret, code }
}

async function stepUp(client, userPassword, { secret, code }) {
  const current = totp(secret)
  await client.post('/auth/step-up', 204, { password: userPassword, code: current === code ? totp(secret, 1) : current })
}

const admin = openClient()
assert.equal((await admin.post('/auth/login', 200, { email: adminEmail, password: adminPassword })).status, 'mfa_enrollment_required')
await stepUp(admin, adminPassword, await enroll(admin))
await admin.send('/review/applications', 403)

async function invite(label, role = 'OpsReviewer') {
  const client = openClient()
  const email = emailFor(label)
  const userPassword = password()
  await admin.post('/admin/staff', 202, { fullName: 'Fictional staff member', email, role,
    team: role === 'OpsReviewer' ? 'Operations' : 'Support' })
  const token = await waitForMailLink(mailpit, email, 'Your portal staff invitation')
  await client.post('/auth/accept-invite', 200, { token, password: userPassword })
  const mfa = await enroll(client)
  return { client, email, userPassword, mfa }
}

const [first, second, { client: agent }] = await Promise.all([
  invite('review-one'), invite('review-two'), invite('journey-agent', 'SupportAgent'),
])
const customer = openClient()
const customerEmail = emailFor('review-customer')
const customerPassword = password()
const pan = `ZZZZZ${String(parseInt(run.slice(0, 6), 16) % 10_000).padStart(4, '0')}Z`
const profile = {
  fullName: 'Fictional reviewer test customer', dateOfBirth: '1990-04-15', mobile: '9000000000', addressLine1: '100 Fictional Lane',
  city: 'Pune', state: 'Maharashtra', pinCode: '411001', pan, employmentType: 'Salaried', annualIncomeInr: '125000.25',
}
await customer.post('/auth/register', 202, { email: customerEmail, password: customerPassword, fullName: profile.fullName,
  consent: true, policyVersion: '1.0' })
await customer.post('/auth/verify-email', 204, { token: await waitForMailLink(mailpit, customerEmail, 'Verify your portal email') })
await customer.post('/auth/login', 200, { email: customerEmail, password: customerPassword })
await customer.mutate('PUT', '/me/profile', 200, profile)
await customer.send('/review/applications', 403)
const products = await customer.send('/products', 200)
const sample = (await customer.send('/kyc/samples', 200)).find((item) => item.id === 'synthetic-proof')
const bytes = await (await fetch(`${origin}${sample.url}`)).arrayBuffer()
const uploadInput = (documentType) => ({
  commandId: randomUUID(), sampleId: sample.id, documentType, sizeBytes: bytes.byteLength, contentType: sample.contentType,
})
const versioned = (state, fields = {}) => ({ commandId: randomUUID(), rowVersion: state.rowVersion, ...fields })

async function expectCustomerNotice(type, entityId) {
  const notifications = await customer.send('/notifications?pageSize=100', 200)
  const matches = notifications.filter((row) => row.type === type && row.entityId === entityId)
  assert.equal(matches.length, 1, `Expected one in-app ${type} notification`)
  assert.equal(matches[0].isRead, false)
}

async function expectUpdateEmail(path, reference, minimum) {
  const expected = `Sign in to view an update for ${reference}.`
  const checked = new Set()
  let matching = 0
  for (let attempt = 0; attempt < 50; attempt++) {
    const response = await fetch(`${mailpit}/api/v1/messages?limit=100`, { signal: AbortSignal.timeout(4_000) })
    assert.equal(response.status, 200)
    const { messages } = await response.json()
    for (const message of messages ?? []) {
      if (checked.has(message.ID) || message.Subject !== 'An update is available in the banking portal' ||
          !message.To.some((recipient) => recipient.Address === customerEmail)) continue
      checked.add(message.ID)
      const delivery = await fetch(`${mailpit}/api/v1/message/${message.ID}`, { signal: AbortSignal.timeout(4_000) })
      assert.equal(delivery.status, 200)
      const { Text } = await delivery.json()
      const lines = Text.trim().split(/\r?\n/).filter(Boolean)
      if (!lines.includes(origin + path)) continue
      assert.deepEqual(lines, [expected, origin + path], 'Email must contain only the generic notice and portal link')
      matching++
    }
    if (matching >= minimum) return
    await pause(1_000)
  }
  assert.fail(`Expected at least ${minimum} generic emails for ${reference}, received ${matching}`)
}

async function attach(app, documentType) {
  const { document, upload } = await customer.post(`${app}/documents`, 201, uploadInput(documentType))
  const body = new FormData()
  for (const [name, value] of Object.entries(upload.fields)) body.append(name, value)
  body.append('file', new Blob([bytes], { type: sample.contentType }), document.originalFilename)
  assert.equal((await fetch(upload.url, {
    method: 'POST', headers: { Origin: origin }, body, redirect: 'error', signal: AbortSignal.timeout(10_000),
  })).status, 204)
  await customer.post(`${app}/documents/${document.id}/complete`, 202, { commandId: randomUUID() })
  for (let retry = 0; retry < 45; retry++) {
    const current = (await customer.send(`${app}/documents`, 200)).find((row) => row.id === document.id)
    if (current?.status === 'CLEAN') return current
    assert.notEqual(current?.status, 'BLOCKED')
    await pause(1_000)
  }
  throw new Error('Synthetic KYC sample did not scan clean before the deadline')
}

async function submitted(code, formData, types) {
  const productId = products.find((product) => product.code === code).id
  const draft = await customer.post('/applications', 201, { commandId: randomUUID(), productId, formData })
  const app = `/applications/${draft.id}`
  const docs = await Promise.all(types.map((type) => attach(app, type)))
  const current = await customer.send(app, 200)
  const state = await customer.post(`${app}/submit`, 200, versioned(current))
  assert.equal(state.status, 'SUBMITTED')
  return { app, docs, state }
}

const { app, docs: [panDoc, addressDoc, incomeDoc], state } = await submitted('CREDIT_CARD', { tier: 'Gold' },
  ['PAN_CARD', 'ADDRESS_PROOF', 'INCOME_PROOF'])
const review = `/review${app}`
const files = '/review/documents'
const queue = (actor, filter = '') => actor.send(`/review/applications${filter ? `?status=${filter}` : ''}`, 200)
const queued = (await queue(first.client)).find((row) => row.id === state.id)
assert.equal(queued.canClaim, true)
assert.deepEqual(Object.keys(queued).sort(), ['canClaim', 'id', 'productId', 'productName', 'referenceNo',
  'rowVersion', 'status', 'submittedAt', 'updatedAt'].sort())
await first.client.send(review, 404)
await first.client.send(`${files}/${panDoc.id}/view-url`, 404)
const claims = [first, second].map(({ client }) => client.post(`${review}/claim`, [200, 404, 409], versioned(queued)))
const claimed = await Promise.all(claims)
assert.equal(claimed.filter((result) => result?.status === 'UNDER_REVIEW').length, 1)
const winner = claimed[0]?.status === 'UNDER_REVIEW' ? first : second
const assigned = winner === first ? second : first
const other = winner.client
const reviewer = assigned.client
await reviewer.send(review, 404)
assert.ok(!(await queue(reviewer)).some((row) => row.id === state.id))
const initial = await other.send(review, 200)
assert.equal(initial.submittedAt, queued.submittedAt)
assert.equal(initial.profile.annualIncomeInr, '125000.25')
assert.equal(initial.incomeReviewRequired, true)
await other.post(`${review}/release`, 409, versioned(queued))
const released = await other.post(`${review}/release`, 200, versioned(initial))
assert.equal(released.status, 'SUBMITTED')
await other.send(review, 404)
await reviewer.post(`${review}/claim`, 200, versioned(released))
let current = await reviewer.send(review, 200)
assert.equal(current.submittedAt, queued.submittedAt)
assert.equal(current.profile.maskedPan, `******${pan.slice(-4)}`)
assert.ok(!JSON.stringify(current).includes(pan))
assert.equal((await reviewer.post(`${review}/decision`, 409,
  versioned(current, { decision: 'APPROVED' }))).code, 'KYC_VERIFICATION_REQUIRED')
assert.equal((await reviewer.post(`${review}/reveal-pan`, 403)).code, 'STEP_UP_REQUIRED')
await stepUp(reviewer, assigned.userPassword, assigned.mfa)
assert.equal((await reviewer.post(`${review}/reveal-pan`, 200)).pan, pan)
await other.post(`${review}/reveal-pan`, 404)
await other.send(`${files}/${panDoc.id}/view-url`, 404)
await customer.send(`${files}/${panDoc.id}/view-url`, 403)
const grant = await reviewer.send(`${files}/${panDoc.id}/view-url`, 200)
const remaining = Date.parse(grant.expiresAt) - Date.now()
assert.ok(remaining > 45_000 && remaining <= 60_000)
const signed = new URL(grant.url)
assert.equal(signed.searchParams.get('X-Amz-Expires'), '60')
const download = await fetch(signed, { signal: AbortSignal.timeout(10_000) })
assert.equal(download.status, 200)
assert.equal(download.headers.get('content-type'), sample.contentType)
assert.match(download.headers.get('content-disposition') ?? '', /^attachment;/)
assert.equal(download.headers.get('cache-control'), 'private, no-store')
assert.deepEqual(await download.arrayBuffer(), bytes)
signed.search = ''
assert.ok([403, 404].includes((await fetch(signed, { signal: AbortSignal.timeout(10_000) })).status))
console.log('Exclusive claim, stale commands, release, masked queue, scoped PAN step-up and private document viewing passed.')

async function docDecision(doc, action, reasonCode) {
  const next = await reviewer.post(`${files}/${doc.id}/${action}`, 200, versioned(current, { reasonCode }))
  current = next
  return next.document
}

assert.equal((await docDecision(addressDoc, 'verify')).status, 'VERIFIED')
assert.equal((await docDecision(incomeDoc, 'verify')).status, 'VERIFIED')
assert.equal((await docDecision(panDoc, 'reject', 'UNREADABLE')).status, 'REJECTED')
const corrections = { message: 'Correct the city and card tier, and replace the PAN sample.',
  requestedFields: ['profile.city', 'form.tier'], requestedDocumentTypes: ['PAN_CARD'] }
const requested = await reviewer.post(`${review}/request-info`, 200, versioned(current, corrections))
assert.equal(requested.status, 'INFO_REQUESTED')
await reviewer.post(`${review}/release`, 409, versioned(requested))
assert.equal((await reviewer.post(`${review}/decision`, 409,
  versioned(requested, { decision: 'APPROVED' }))).code, 'APPLICATION_STATE_INVALID')
assert.deepEqual((await customer.send(app, 200)).informationRequest.requestedFields, corrections.requestedFields)
await expectCustomerNotice('APPLICATION_INFO_REQUESTED', state.id)
await expectUpdateEmail(app, state.referenceNo, 2)

const sampleTicket = (await customer.send('/tickets/assistant-samples', 200)).find((item) => item.category === 'KYC_DOCUMENTS')
assert.ok(sampleTicket)
const ticket = await customer.post('/tickets', 201, {
  commandId: randomUUID(), category: sampleTicket.category, subject: sampleTicket.subject,
  message: sampleTicket.message, applicationId: state.id,
})
const support = `/agent/tickets/${ticket.id}`
const publicTicket = `/tickets/${ticket.id}`
await customer.post(support + '/analysis', 403)
await reviewer.post(support + '/analysis', 403)
await agent.send(review, 403)
await agent.post(support + '/analysis', 404)
const ownedTicket = await agent.post(support + '/claim', 200, versioned(ticket))
const supportNote = 'Private synthetic routing note for the assigned support agent.'
const noted = await agent.post(support + '/notes', 200, versioned(ownedTicket, { body: supportNote }))
const assignedTicket = await agent.send(support, 200)
assert.equal(assignedTicket.linkedApplication.application.referenceNo, state.referenceNo)
assert.ok(assignedTicket.linkedApplication.documents.some((doc) => doc.documentType === 'PAN_CARD' && doc.status === 'REJECTED'))
assert.ok(!JSON.stringify(assignedTicket.linkedApplication).includes(pan))

const result = await agent.post(support + '/analysis', 200)
assert.equal(result.provider, 'Mock')
assert.match(result.model, /^offline-mock-v\d+$/)
assert.ok(result.analysis?.summary, `Expected usable KYC analysis. Rule codes ${result.ruleCodes.join(', ')}`)
assert.equal(result.analysis.sentiment?.label, 'neutral')
assert.ok(!JSON.stringify(result).includes(supportNote))
assert.ok(!JSON.stringify(result).includes(pan))
const draftIndex = result.analysis.suggestedReplies.findIndex((reply) => reply.templateCode === 'T-04')
const action = result.analysis.nextActions.find((row) => row.id === 'REQUEST_DOC_RESUBMISSION')
assert.ok(draftIndex >= 0 && action, 'Expected the replacement reply and action')
assert.deepEqual(action.parameters, { doc_type: 'PAN_CARD' })
const analysisUse = { analysisId: result.id, rowVersion: noted.rowVersion }
const prepared = await agent.post(`${support}/analysis/drafts/${draftIndex}/prepare`, 200, analysisUse)
assert.equal(prepared.intent, 'REPLY_COMPOSER')
assert.match(prepared.draft, /upload a suitable replacement/i)
const recommendation = await agent.post(support + '/actions/' + action.id, 200, versioned(noted, {
  analysisId: result.id, confirmed: true, parameters: action.parameters,
}))
assert.equal(recommendation.intent, 'REPLY_COMPOSER')
assert.match(recommendation.draft, /replace the requested pan card/i)
assert.equal((await customer.send(publicTicket, 200)).messages.length, 1)
assert.equal((await customer.send(app, 200)).rowVersion, requested.rowVersion)
await agent.post(`/agent/analysis/${result.id}/feedback`, 204, { itemType: 'reply', itemIndex: draftIndex, outcome: 'edited' })
const edited = prepared.draft + ' The original information request lists every correction you need to make.'
await agent.post(support + '/messages', 200, versioned(noted, { body: edited }))
const publicMessages = (await customer.send(publicTicket, 200)).messages
assert.equal(publicMessages.length, 2)
assert.ok(publicMessages.some((message) => message.body === edited && message.sender === 'Support team'))
assert.ok(!publicMessages.some((message) => message.body === supportNote || message.isInternalNote))
await expectCustomerNotice('TICKET_AGENT_REPLIED', ticket.id)
await expectUpdateEmail(publicTicket, ticket.referenceNo, 1)
console.log('Linked KYC ticket, isolated notes, labelled mock analysis, explicit draft preparation and edited support reply passed.')
assert.equal((await customer.post(`${app}/resubmit`, 409,
  versioned(requested, { confirmedProfileFields: ['profile.city'] }))).code, 'REQUESTED_INFORMATION_PENDING')
assert.equal((await customer.mutate('PUT', app, 409,
  versioned(requested, { formData: { tier: 'Classic', extra: 'Fictional' } }))).code, 'REQUESTED_FIELDS_ONLY')
await customer.post(`${app}/documents`, 409, uploadInput('ADDRESS_PROOF'))
await customer.mutate('PUT', '/me/profile', 200, { ...profile, city: 'Mumbai', fullName: 'Unrelated fictional profile change' })
const saved = await customer.mutate('PUT', app, 200, versioned(requested, { formData: { tier: 'Classic' } }))
assert.equal((await customer.post(`${app}/resubmit`, 409,
  versioned(saved, { confirmedProfileFields: ['profile.city'] }))).code, 'KYC_PENDING')
const replacement = await attach(app, 'PAN_CARD')
assert.equal(replacement.attemptNo, panDoc.attemptNo + 1)
const ready = await customer.send(app, 200)
const correctionCommand = versioned(ready, { confirmedProfileFields: ['profile.city'] })
assert.equal((await customer.post(`${app}/resubmit`, 200, correctionCommand)).status, 'UNDER_REVIEW')
assert.equal((await customer.post(`${app}/resubmit`, 200, correctionCommand)).status, 'UNDER_REVIEW')
current = await reviewer.send(review, 200)
assert.equal(current.snapshotRevision, 2)
assert.equal(current.profile.city, 'Mumbai')
assert.equal(current.profile.fullName, profile.fullName)
assert.equal(current.formData.tier, 'Classic')
assert.equal(current.informationRequest, null)
assert.equal(current.documents.find((item) => item.id === panDoc.id).status, 'SUPERSEDED')
assert.equal(current.documents.find((item) => item.id === addressDoc.id).status, 'VERIFIED')
assert.equal((await reviewer.post(`${review}/decision`, 409,
  versioned(current, { decision: 'APPROVED' }))).code, 'KYC_VERIFICATION_REQUIRED')
await docDecision(replacement, 'verify')
const note = 'Synthetic internal review note'
const approval = versioned(current, { decision: 'APPROVED', note })
const approved = await reviewer.post(`${review}/decision`, 200, approval)
assert.equal(approved.status, 'APPROVED')
assert.deepEqual(await reviewer.post(`${review}/decision`, 200, approval), approved)
assert.equal((await reviewer.send(review, 200)).decisionNote, note)
const customerResult = await customer.send(app, 200)
assert.equal(customerResult.status, 'APPROVED')
assert.ok(!JSON.stringify(customerResult).includes(note))
assert.ok(customerResult.history.some((entry) => entry.fromStatus === 'UNDER_REVIEW' && entry.toStatus === 'INFO_REQUESTED'))
assert.ok(customerResult.history.some((entry) => entry.fromStatus === 'INFO_REQUESTED' && entry.toStatus === 'UNDER_REVIEW'))
assert.equal(customerResult.history.at(-1).toStatus, 'APPROVED')
await expectCustomerNotice('APPLICATION_APPROVED', state.id)
await expectUpdateEmail(app, state.referenceNo, 3)
await reviewer.post(`${review}/decision`, 409, versioned(approved, { decision: 'REJECTED', reasonCode: 'IDENTITY_MISMATCH' }))
await customer.post(`${app}/withdraw`, 409, versioned(approved, { confirmed: true }))
await reviewer.post(`${review}/reveal-pan`, 404)
await reviewer.send(`${files}/${replacement.id}/view-url`, 404)
const updates = await reviewer.send('/notifications', 200)
assert.ok(updates.some((item) => item.entityId === state.id && item.type === 'APPLICATION_RESUBMITTED'))
console.log('Requested-only edits, append-only snapshots, replacement scan and verification, immutable approval, and reviewer notification passed.')

const deposit = await submitted('FIXED_DEPOSIT', { amountInr: 50_000, tenureMonths: 12 }, ['PAN_CARD', 'ADDRESS_PROOF'])
const depositReview = `/review${deposit.app}`
const depositClaim = await reviewer.post(`${depositReview}/claim`, 200, versioned(deposit.state))
const pending = await reviewer.post(`${depositReview}/request-info`, 200,
  versioned(depositClaim, { message: 'Confirm the city on the synthetic profile.', requestedFields: ['profile.city'], requestedDocumentTypes: [] }))
const requestId = (await customer.send(deposit.app, 200)).informationRequest.id
const staff = await admin.send('/admin/staff', 200)
await admin.post(`/admin/staff/${staff.find((user) => user.email === assigned.email).id}/deactivate`, 204)
await reviewer.send(depositReview, 401)
const unassigned = await customer.send(deposit.app, 200)
assert.equal(unassigned.status, 'INFO_REQUESTED')
assert.equal(unassigned.informationRequest.id, requestId)
assert.equal(unassigned.informationRequest.waitingForReviewer, true)
assert.ok(unassigned.rowVersion > pending.rowVersion)
assert.equal((await customer.post(`${deposit.app}/resubmit`, 409,
  versioned(unassigned, { confirmedProfileFields: ['profile.city'] }))).code, 'REVIEW_REASSIGNMENT_PENDING')
const requeued = (await queue(other, 'INFO_REQUESTED')).find((row) => row.id === deposit.state.id)
assert.equal(requeued.canClaim, true)
const reassigned = await other.post(`${depositReview}/claim`, 200, versioned(requeued))
assert.equal(reassigned.status, 'INFO_REQUESTED')
const resubmitted = await customer.post(`${deposit.app}/resubmit`, 200,
  versioned(reassigned, { confirmedProfileFields: ['profile.city'] }))
await other.post(`${depositReview}/decision`, 400, versioned(resubmitted, { decision: 'REJECTED' }))
const reasonCode = 'IDENTITY_MISMATCH'
await other.post(`${depositReview}/decision`, 200, versioned(resubmitted, { decision: 'REJECTED', reasonCode, note }))
const denied = await customer.send(deposit.app, 200)
assert.equal(denied.status, 'REJECTED')
assert.equal(denied.history.at(-1).toStatus, 'REJECTED')
await expectCustomerNotice('APPLICATION_REJECTED', deposit.state.id)
await expectUpdateEmail(deposit.app, deposit.state.referenceNo, 3)
const options = await other.send('/review/options', 200)
assert.deepEqual(denied.rejection, options.applicationRejections.find((reason) => reason.code === reasonCode))
assert.ok(!JSON.stringify(denied).includes(note))
await other.send('/admin/audit-logs', 403)
const audit = await admin.send('/admin/audit-logs?pageSize=100', 200)
for (const action of ['AI_ANALYSIS_FINISHED', 'AI_DRAFT_PREPARED', 'AI_ACTION_PREPARED', 'AI_FEEDBACK_RECORDED',
  'APPLICATION_PAN_REVEALED', 'DOCUMENT_VIEW_GRANTED', 'DOCUMENT_VERIFIED', 'DOCUMENT_REJECTED',
  'APPLICATION_INFO_REQUESTED', 'APPLICATION_RESUBMITTED', 'APPLICATION_APPROVED', 'APPLICATION_REJECTED']) {
  assert.ok(audit.some((entry) => entry.action === action), `Expected committed audit event ${action}`)
}
assert.ok(!JSON.stringify(audit).includes(pan) && !JSON.stringify(audit).includes(note))
console.log('Deactivation, preserved information requests, reassignment, coded rejection, generic decision emails, and sanitized audit passed.')
