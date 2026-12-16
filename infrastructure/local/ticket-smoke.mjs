import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { randomBytes, randomUUID } from 'node:crypto'
import { setTimeout as pause } from 'node:timers/promises'
import { Client, totp, waitForMailLink } from './acceptance-client.mjs'

const [origin, mailpit, project] = process.argv.slice(2)
assert.match(project ?? '', /^banking-portal-phase7-[a-z0-9-]+$/)
assert.match(origin ?? '', /^http:\/\/localhost:\d+$/)
assert.match(mailpit ?? '', /^http:\/\/localhost:\d+$/)
const run = randomBytes(5).toString('hex')
const email = (kind) => `${kind}-${run}@banking.test`
const password = () => `Violet-delta-${randomBytes(16).toString('hex')}`
const browser = () => new Client(origin, undefined, { retryLimited: true })
const link = (recipient, subject) => waitForMailLink(mailpit, recipient, subject)
const admin = browser()
const adminPassword = password()

function compose(args, options = {}) {
  const result = spawnSync('docker', ['compose', '--project-name', project, ...args], { encoding: 'utf8', timeout: 60_000, ...options })
  assert.equal(result.status, 0, result.stderr)
  return result.stdout.trim()
}

function sql(statement) {
  return compose(['exec', '-T', 'postgres', 'psql', '-U', 'postgres', '-d', 'banking_portal', '-XqAt', '-v', 'ON_ERROR_STOP=1'],
    { input: statement })
}

async function until(probe, message) {
  for (let attempt = 0; attempt < 40; attempt++) {
    const result = await probe()
    if (result) return result
    await pause(1_000)
  }
  throw new Error(message)
}

async function restartWorker() {
  compose(['restart', 'api'])
  await until(async () => (await fetch(`${origin}/api/v1/health`).catch(() => null))?.ok, 'API did not recover after restart')
}

async function enroll(client) {
  const { secret } = await client.post('/auth/mfa/setup', 200)
  const code = totp(secret)
  assert.equal((await client.post('/auth/mfa/verify', 200, { code })).status, 'authenticated')
  return { secret, code }
}

compose(['run', '--rm', '--no-deps', '-e', 'Admin__Email', '-e', 'Admin__Password', 'api', '--seed-admin'],
  { env: { ...process.env, Admin__Email: email('ticket-admin'), Admin__Password: adminPassword } })
await admin.post('/auth/login', 200, { email: email('ticket-admin'), password: adminPassword })
const mfa = await enroll(admin)
const currentCode = totp(mfa.secret)
await admin.post('/auth/step-up', 204, { password: adminPassword, code: currentCode === mfa.code ? totp(mfa.secret, 1) : currentCode })
await admin.send('/agent/tickets', 403)

async function staff(label, role = 'SupportAgent', isLead = false) {
  const client = browser()
  const address = email(label)
  await admin.post('/admin/staff', 202, { email: address, fullName: 'Fictional support staff', role, team: 'Service', isLead })
  await client.post('/auth/accept-invite', 200, { token: await link(address, 'Your portal staff invitation'), password: password() })
  await enroll(client)
  return { client, email: address }
}

async function customer(label) {
  const client = browser()
  const address = email(label)
  const secret = password()
  await client.post('/auth/register', 202, { fullName: 'Fictional support customer', email: address,
    password: secret, consent: true, policyVersion: '1.0' })
  await client.post('/auth/verify-email', 204, { token: await link(address, 'Verify your portal email') })
  await client.post('/auth/login', 200, { email: address, password: secret })
  return client
}

const [a, b, lead, reviewer, otherReviewer, owner, foreign] = await Promise.all([
  staff('ticket-agent-a'), staff('ticket-agent-b'), staff('ticket-lead', 'SupportAgent', true),
  staff('ticket-reviewer', 'OpsReviewer'), staff('ticket-reviewer-other', 'OpsReviewer'),
  customer('ticket-customer'), customer('ticket-foreign'),
])
await owner.send('/agent/tickets', 403)
await reviewer.client.send('/tickets', 403)
await a.client.send('/review/escalations', 403)
const make = (category, applicationId, subject = 'Synthetic demo request') => ({
  commandId: randomUUID(), subject, message: 'This is a fictional request for help.', category, applicationId,
})
const command = (ticket, fields = {}) => ({ commandId: randomUUID(), rowVersion: ticket.rowVersion, ...fields })
const agentPath = (ticket) => `/agent/tickets/${ticket.id}`
const customerPath = (ticket) => `/tickets/${ticket.id}`
const queue = (client) => client.send('/agent/tickets', 200)
const patch = (client, ticket, operation, expected = 200, fields = {}) =>
  client.mutate('PATCH', agentPath(ticket), expected, command(ticket, { operation, ...fields }))
const post = (client, ticket, action, expected = 200, fields = {}) =>
  client.post(`${agentPath(ticket)}/${action}`, expected, command(ticket, fields))

const catalogue = await owner.send('/products', 200)
const productId = catalogue.find((item) => item.code === 'FIXED_DEPOSIT').id
const foreignApp = await foreign.post('/applications', 201, { commandId: randomUUID(), productId, formData: {} })
await owner.post('/tickets', 404, make('APPLICATION_STATUS', foreignApp.id))
await owner.post('/tickets', 400, make('NOT_A_CATEGORY'))
await owner.mutate('PUT', '/me/profile', 200, {
  fullName: 'Fictional support customer', dateOfBirth: '1992-10-05', mobile: '9000000000', addressLine1: '42 Fictional Road',
  city: 'Pune', state: 'Maharashtra', pinCode: '411001', pan: 'ZZZZZ7412Z', employmentType: 'Salaried', annualIncomeInr: '123000.00',
})
const app = await owner.post('/applications', 201, { commandId: randomUUID(), productId, formData: { amountInr: 50_000, tenureMonths: 12 } })
const ap = `/applications/${app.id}`
const sample = (await owner.send('/kyc/samples', 200)).find((item) => item.id === 'synthetic-proof')
const bytes = await (await fetch(`${origin}${sample.url}`)).arrayBuffer()
for (const documentType of ['PAN_CARD', 'ADDRESS_PROOF']) {
  const item = await owner.post(`${ap}/documents`, 201, { commandId: randomUUID(), documentType, sampleId: sample.id,
    contentType: sample.contentType, sizeBytes: bytes.byteLength })
  const body = new FormData()
  for (const [key, value] of Object.entries(item.upload.fields)) body.append(key, value)
  body.append('file', new Blob([bytes], { type: sample.contentType }), item.document.originalFilename)
  assert.equal((await fetch(item.upload.url, { method: 'POST', body, headers: { Origin: origin } })).status, 204)
  await owner.post(`${ap}/documents/${item.document.id}/complete`, 202, { commandId: randomUUID() })
}
await until(async () => (await owner.send(`${ap}/documents`, 200)).filter((doc) => doc.status === 'CLEAN').length === 2, 'KYC samples did not scan clean')
const submitted = await owner.post(`${ap}/submit`, 200, command(await owner.send(ap, 200)))
for (const id of [app.id, foreignApp.id]) assert.match(id, /^[0-9a-f-]{36}$/)
sql(`UPDATE applications SET "Status" = 'UNDER_REVIEW', "SubmittedAt" = now() - interval '6 days' WHERE "Id" = '${app.id}';`)
const mainInput = make('APPLICATION_STATUS', app.id, 'Fictional subject for the assigned agent only')
const main = await owner.post('/tickets', 201, mainInput)
assert.equal((await owner.post('/tickets', 201, mainInput)).id, main.id)
assert.equal((await owner.post('/tickets', 409, { ...mainInput, subject: 'Changed fictional command' })).code, 'COMMAND_REUSED')
const repeat = await owner.post('/tickets', 201, make('APPLICATION_STATUS', app.id))
sql(`UPDATE applications SET "Status" = 'SUBMITTED' WHERE "Id" = '${app.id}';`)
const fraud = await owner.post('/tickets', 201, make('FRAUD_SECURITY'))
const cap = await Promise.all(Array.from({ length: 4 }, () => owner.post('/tickets', [201, 409], make('TECHNICAL_ISSUE'))))
assert.equal(cap.filter((item) => item.id).length, 2)
assert.equal(cap.filter((item) => item.code === 'TICKET_ACTIVE_LIMIT').length, 2)
const [seniorTicket, waitingTicket] = cap.filter((item) => item.id)
assert.equal((await owner.send('/tickets', 200)).length, 5)
assert.equal((await queue(a.client)).find((item) => item.id === main.id).priority, 'HIGH')
assert.equal((await queue(a.client)).find((item) => item.id === repeat.id).priority, 'URGENT')
assert.ok(!(await queue(a.client)).some((item) => item.id === fraud.id))
assert.equal((await queue(lead.client))[0].priority, 'URGENT')
assert.ok(!JSON.stringify(await queue(a.client)).includes(mainInput.subject))
await a.client.send(agentPath(main), 404)
await foreign.send(customerPath(main), 404)
await foreign.post(`${customerPath(main)}/messages`, 404, command(main, { body: 'Fictional unrelated customer' }))
await post(a.client, fraud, 'claim', 404)
const races = await Promise.all([post(a.client, main, 'claim', [200, 404, 409]), post(b.client, main, 'claim', [200, 404, 409])])
assert.equal(races.filter((item) => item?.status === 'IN_PROGRESS').length, 1)
const incumbent = races[0]?.status === 'IN_PROGRESS' ? a : b
const next = incumbent === a ? b : a
const first = incumbent.client
const second = next.client
let state = races.find((item) => item?.status === 'IN_PROGRESS')
const start = (await first.send(agentPath(main), 200)).sla
const assigned = await first.send(agentPath(main), 200)
assert.equal(assigned.linkedApplication.application.referenceNo, submitted.referenceNo)
assert.deepEqual(assigned.linkedApplication.documents.map((row) => Object.keys(row).sort()), [['documentType', 'status'], ['documentType', 'status']])
assert.ok(!JSON.stringify(assigned).includes('ZZZZZ7412Z'))
await second.send(agentPath(main), 404)
await second.send(`${agentPath(main)}/applications`, 404)
await first.send(`${agentPath(main)}/applications`, 404)
await post(first, main, 'notes', 409, { body: 'A fictional stale write' })
state = await post(first, state, 'notes', 200, { body: 'Private fictional support note' })
assert.ok(!(await owner.send(customerPath(main), 200)).messages.some((item) => item.body.includes('Private fictional')))
assert.equal((await first.send(agentPath(main), 200)).sla.firstRespondedAt, null)
const escalated = { kind: 'REVIEWER', reasonCode: 'REVIEW_DELAY', confirmed: true }
state = await post(first, state, 'escalations', 200, escalated)
assert.equal((await post(first, state, 'escalations', 409, escalated)).code, 'TICKET_ESCALATION_EXISTS')
const reviewRows = await reviewer.client.send('/review/escalations', 200)
assert.equal(reviewRows.length, 1)
assert.equal(reviewRows[0].canResolve, false)
assert.ok(!JSON.stringify(reviewRows).includes(mainInput.subject))
const resolveEscalation = { commandId: randomUUID(), confirmed: true }
await reviewer.client.post(`/review/escalations/${reviewRows[0].id}/resolve`, 404, resolveEscalation)
await reviewer.client.post(`/review${ap}/claim`, 200, command(submitted))
assert.deepEqual(await otherReviewer.client.send('/review/escalations', 200), [])
await otherReviewer.client.post(`/review/escalations/${reviewRows[0].id}/resolve`, 404, resolveEscalation)
await reviewer.client.post(`/review/escalations/${reviewRows[0].id}/resolve`, 204, resolveEscalation)
await reviewer.client.post(`/review/escalations/${reviewRows[0].id}/resolve`, 204, resolveEscalation)
state = (await first.send(agentPath(main), 200)).ticket
assert.ok((await first.send(`${agentPath(main)}/escalations`, 200))[0].resolvedAt)

state = await post(first, state, 'messages', 200, { body: 'Please confirm which fictional product you selected.', requestInformation: true })
assert.equal(state.status, 'WAITING_ON_CUSTOMER')
const beforeRelease = (await first.send(agentPath(main), 200)).sla
assert.ok(beforeRelease.firstRespondedAt)
assert.equal(beforeRelease.paused, true)
state = await post(first, state, 'release')
assert.equal(state.status, 'WAITING_ON_CUSTOMER')
await first.send(agentPath(main), 404)
state = await post(second, state, 'claim')
assert.equal(state.status, 'WAITING_ON_CUSTOMER')
assert.equal((await second.send(agentPath(main), 200)).sla.resolutionDueAt, beforeRelease.resolutionDueAt)
assert.match(main.id, /^[0-9a-f-]{36}$/)
sql(`UPDATE ticket_sla_cycles SET "PausedAt" = "PausedAt" - interval '2 hours' WHERE "TicketId" = '${main.id}' AND "CycleNo" = 1;`)
state = await owner.post(`${customerPath(main)}/messages`, 200, command(state, { body: 'Fictional deposit selected.' }))
assert.equal(state.status, 'IN_PROGRESS')
const after = (await second.send(agentPath(main), 200)).sla
assert.equal(after.paused, false)
assert.equal(after.firstResponseDueAt, start.firstResponseDueAt)
assert.ok(Date.parse(after.resolutionDueAt) >= Date.parse(beforeRelease.resolutionDueAt) + 7_200_000)
assert.ok((await second.send('/notifications?pageSize=100', 200)).some((row) => row.entityId === main.id && row.type === 'TICKET_CUSTOMER_REPLIED'))
assert.ok((await owner.send(customerPath(main), 200)).messages.some((row) => row.sender === 'Support team'))
state = await patch(second, state, 'priority', 200, { priority: 'NORMAL' })
assert.equal(Date.parse((await second.send(agentPath(main), 200)).sla.firstResponseDueAt),
  Date.parse(start.firstResponseDueAt) + 4 * 3_600_000)
state = await patch(second, state, 'resolve')
assert.equal(state.status, 'RESOLVED')
const extra = await owner.post('/tickets', 201, make('TECHNICAL_ISSUE'))
assert.equal((await owner.post(`${customerPath(main)}/reopen`, 409, command(state))).code, 'TICKET_ACTIVE_LIMIT')
await owner.post(`${customerPath(extra)}/close`, 400, command(extra))
assert.equal((await owner.post(`${customerPath(extra)}/close`, 200, command(extra, { confirmed: true }))).status, 'CLOSED')
state = await owner.post(`${customerPath(main)}/reopen`, 200, command(state))
assert.equal((await second.send(agentPath(main), 200)).sla.cycle, 2)
state = await patch(second, state, 'resolve')
sql(`UPDATE tickets SET "ResolvedAt" = now() - interval '4 days' WHERE "Id" = '${main.id}';`)
await restartWorker()
await until(async () => (await owner.send(customerPath(main), 200)).status === 'CLOSED', 'Resolved ticket did not auto-close')
const closed = await owner.send(customerPath(main), 200)
await owner.post(`${customerPath(main)}/reopen`, 409, command(closed))
await post(second, closed, 'notes', 409, { body: 'Closed tickets are immutable.' })
console.log('Ownership, redacted queue, active cap, claim race, isolated notes, reviewer escalation, SLA pause and resume, and auto-close passed.')

let seniorState = await post(first, seniorTicket, 'claim')
const eligible = await first.send(`${agentPath(seniorState)}/applications`, 200)
assert.ok(eligible.some((item) => item.id === app.id))
assert.ok(!eligible.some((item) => item.id === foreignApp.id))
await patch(first, seniorState, 'link', 404, { confirmed: true, applicationId: foreignApp.id })
seniorState = await patch(first, seniorState, 'link', 200, { confirmed: true, applicationId: app.id })
seniorState = await post(first, seniorState, 'escalations', 200, { kind: 'SENIOR', reasonCode: 'OTHER', confirmed: true })
await first.send(agentPath(seniorState), 404)
await post(second, seniorState, 'claim', 404)
seniorState = await post(lead.client, seniorState, 'claim')
seniorState = await post(lead.client, seniorState, 'escalations', 200, { kind: 'COMPLIANCE', reasonCode: 'POLICY_CONCERN', confirmed: true })
await post(lead.client, seniorState, 'escalations', 409, { kind: 'COMPLIANCE', reasonCode: 'POLICY_CONCERN', confirmed: true })
const flags = await lead.client.send(`${agentPath(seniorState)}/escalations`, 200)
const flag = flags.find((row) => row.kind === 'COMPLIANCE')
assert.ok(flag && flag.resolvedAt === null)
await post(lead.client, seniorState, `escalations/${flag.id}/resolve`, 200, { confirmed: true })
const fraudState = await post(lead.client, fraud, 'claim')
await patch(lead.client, fraudState, 'priority', 400, { priority: 'LOW' })

let pending = await post(first, waitingTicket, 'claim')
pending = await post(first, pending, 'messages', 200, { body: 'Please reply with the fictional issue.', requestInformation: true })
const staffRows = await admin.send('/admin/staff', 200)
await admin.post(`/admin/staff/${staffRows.find((row) => row.email === incumbent.email).id}/deactivate`, 204)
await first.send(agentPath(waitingTicket), 401)
const requeued = (await queue(second)).find((item) => item.id === waitingTicket.id)
assert.equal(requeued.canClaim, true)
assert.equal(requeued.status, 'WAITING_ON_CUSTOMER')
await post(second, requeued, 'claim')

const complaint = await foreign.post('/tickets', 201, make('COMPLAINT'))
const complaintAssigned = await post(second, complaint, 'claim')
assert.equal((await patch(second, complaintAssigned, 'resolve', 409)).code, 'COMPLAINT_REPLY_REQUIRED')
assert.match(complaint.id, /^[0-9a-f-]{36}$/)
sql(`UPDATE ticket_sla_cycles SET "StartedAt" = now() - interval '7 hours', "FirstResponseDueAt" = now() + interval '1 hour'
     WHERE "TicketId" = '${complaint.id}';`)
await restartWorker()
const signal = (type) => second.send('/notifications?pageSize=100', 200)
  .then((items) => items.some((row) => row.entityId === complaint.id && row.type === type))
await until(() => signal('TICKET_SLA_AT_RISK'), '80% first-response SLA notice was not emitted')
sql(`UPDATE ticket_sla_cycles SET "FirstResponseDueAt" = now() - interval '1 second' WHERE "TicketId" = '${complaint.id}';`)
await restartWorker()
await until(async () => (await queue(lead.client)).some((row) => row.id === complaint.id && row.escalationLevel === 1 && row.sla.firstBreached),
  'Breached complaint did not route to the senior queue')
assert.ok(!(await queue(second)).some((row) => row.id === complaint.id))
const leadAlerts = await lead.client.send('/notifications?pageSize=100', 200)
assert.ok(leadAlerts.some((row) => row.entityId === complaint.id && row.type === 'TICKET_SLA_BREACHED'))
assert.ok(leadAlerts.some((row) => row.entityId === complaint.id && row.type === 'TICKET_SENIOR_ROUTED'))
console.log('Application linking, lead-only fraud and senior queues, compliance flags, agent deactivation, 80% reminders and breach routing passed.')

const customerNotices = await owner.send('/notifications?pageSize=100', 200)
assert.ok(customerNotices.some((row) => row.entityId === main.id && row.type === 'TICKET_AGENT_REPLIED'))
assert.equal(customerNotices.filter((row) => row.entityId === main.id && row.type === 'TICKET_RESOLVED').length, 2)
assert.ok(!JSON.stringify(customerNotices).includes('Private fictional support note'))
await until(async () => {
  const { messages } = await (await fetch(`${mailpit}/api/v1/messages?limit=100`)).json()
  let count = 0
  for (const item of messages.filter((row) => row.Subject === 'An update is available in the banking portal' &&
    row.To.some((target) => target.Address === email('ticket-customer')))) {
    const { Text } = await (await fetch(`${mailpit}/api/v1/message/${item.ID}`)).json()
    if (Text.includes(main.referenceNo)) {
      assert.ok(Text.includes(`${origin}${customerPath(main)}`))
      assert.doesNotMatch(Text, /resolved|replied|Private fictional|confirm which/i)
      count++
    }
  }
  return count >= 3
}, 'Generic email nudges for the agent reply and two resolutions did not arrive')
console.log('Customer ticket updates and content-free SMTP links passed.')
