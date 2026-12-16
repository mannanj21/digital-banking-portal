import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { randomBytes, randomUUID } from 'node:crypto'
import { setTimeout as pause } from 'node:timers/promises'
import { Client, totp, waitForMailLink } from './acceptance-client.mjs'

const [origin, mailpit, project] = process.argv.slice(2)
assert.match(project ?? '', /^banking-portal-phase6-[a-z0-9-]+$/)
assert.match(origin ?? '', /^http:\/\/localhost:\d+$/)
assert.match(mailpit ?? '', /^http:\/\/localhost:\d+$/)
const run = randomBytes(6).toString('hex')

function compose(args, input) {
  const result = spawnSync('docker', ['compose', '--project-name', project, ...args],
    { encoding: 'utf8', input, timeout: 60_000 })
  assert.equal(result.status, 0, result.stderr)
  return result.stdout.trim()
}

function sql(statement) {
  return compose(['exec', '-T', 'postgres', 'psql', '-U', 'postgres', '-d', 'banking_portal',
    '-XqAt', '-v', 'ON_ERROR_STOP=1'], statement)
}

async function until(check, message) {
  for (let attempt = 0; attempt < 35; attempt++) {
    const result = await check()
    if (result) return result
    await pause(1_000)
  }
  throw new Error(message)
}

async function restartWorker() {
  compose(['restart', 'api'])
  await until(async () => (await fetch(`${origin}/api/v1/health`).catch(() => null))?.ok,
    'The restarted API did not become ready')
}

async function register(label, verify = true) {
  const client = new Client(origin, undefined, { retryLimited: true })
  const email = `${label}-${run}@banking.test`
  const password = `Violet-delta-${randomBytes(16).toString('hex')}`
  await client.post('/auth/register', 202, { fullName: 'Fictional notification customer', email, password, consent: true, policyVersion: '1.0' })
  if (verify) {
    await client.post('/auth/verify-email', 204, { token: await waitForMailLink(mailpit, email, 'Verify your portal email') })
    await client.post('/auth/login', 200, { email, password })
  }
  return { client, email, password }
}

const { client: owner, email: ownerEmail, password: ownerPassword } = await register('notification-owner')
const { client: other, email: otherEmail } = await register('notification-other')
await new Client(origin).send('/notifications/unread-count', 401)
await owner.mutate('PATCH', '/me/notification-preferences', 200, { emailUpdatesEnabled: false })
const catalogue = await owner.send('/products', 200)
async function draft(client, product) {
  return client.post('/applications', 201, { productId: catalogue.find((item) => item.code === product).id,
    commandId: randomUUID(), formData: {} })
}
const reminder = await draft(owner, 'SAVINGS_ACCOUNT')
const expiry = await draft(owner, 'FIXED_DEPOSIT')
const mailed = await draft(other, 'SAVINGS_ACCOUNT')
await owner.post('/notifications/read-all', 204)
await other.post('/notifications/read-all', 204)
for (const id of [reminder.id, expiry.id, mailed.id]) assert.match(id, /^[0-9a-f-]{36}$/)
sql(`
UPDATE applications SET "ExpiresAt" = now() + interval '4 days' WHERE "Id" IN ('${reminder.id}', '${mailed.id}');
UPDATE applications SET "ExpiresAt" = now() - interval '1 second' WHERE "Id" = '${expiry.id}';
`)
await restartWorker()
const notices = await until(async () => {
  const rows = (await owner.send('/notifications', 200)).filter((row) => row.type !== 'DRAFT_CREATED')
  return rows.length === 2 && rows
}, 'Expected committed draft reminder and expiry notices')
assert.deepEqual(new Set(notices.map((row) => row.type)), new Set(['DRAFT_EXPIRING', 'DRAFT_EXPIRED']))
const expired = await owner.send(`/applications/${expiry.id}`, 200)
assert.equal(expired.status, 'EXPIRED')
assert.equal(expired.rowVersion, expiry.rowVersion + 1)
assert.equal(expired.history.at(-1).actorRole, 'System')
await owner.post(`/applications/${expiry.id}/submit`, 409, { commandId: randomUUID(), rowVersion: expired.rowVersion })
assert.equal(sql(`SELECT count(*) FROM audit_logs WHERE "EntityId" = '${expiry.id}' AND "Action" = 'DRAFT_EXPIRED';`), '1')
assert.equal(sql(`SELECT count(*) FROM notifications WHERE "EntityId" IN ('${reminder.id}', '${expiry.id}') AND "EmailQueued";`), '0')
assert.deepEqual(await owner.send('/notifications/unread-count', 200), { count: 2 })
await other.post(`/notifications/${notices[0].id}/read`, 404)
await owner.send(`/notifications/${notices[0].id}/read`, 400, { method: 'POST' })
await owner.post(`/notifications/${notices[0].id}/read`, 204)
await owner.post(`/notifications/${notices[0].id}/read`, 204)
assert.deepEqual(await owner.send('/notifications/unread-count', 200), { count: 1 })
assert.equal((await owner.send('/notifications', 200)).find((row) => row.id === notices[0].id).isRead, true)
await owner.post('/notifications/read-all', 204)
await owner.post('/notifications/read-all', 204)
assert.deepEqual(await owner.send('/notifications/unread-count', 200), { count: 0 })
assert.deepEqual(await other.send('/notifications/unread-count', 200), { count: 1 })

await until(async () => {
  const { messages } = await (await fetch(`${mailpit}/api/v1/messages?limit=100`)).json()
  const nudges = messages.filter((message) => message.Subject === 'An update is available in the banking portal')
  assert.ok(nudges.every((message) => message.To.every((to) => to.Address !== ownerEmail)))
  const match = nudges.find((message) => message.To.some((to) => to.Address === otherEmail))
  if (!match) return false
  const { Text } = await (await fetch(`${mailpit}/api/v1/message/${match.ID}`)).json()
  assert.ok(Text.includes(mailed.referenceNo) && Text.includes(`${origin}/applications/${mailed.id}`))
  assert.doesNotMatch(Text, /reminder|deadline|expir|draft|rejected|approved/i)
  return true
}, 'Expected generic reminder email in Mailpit')
await until(() => sql("SELECT count(*) FROM outbox_events WHERE \"Status\" = 'PENDING';") === '0', 'Expected committed delivery receipts')
await restartWorker()
assert.equal((await owner.send('/notifications', 200)).filter((row) => row.type !== 'DRAFT_CREATED').length, 2)
assert.equal((await other.send('/notifications', 200)).filter((row) => row.type === 'DRAFT_EXPIRING').length, 1)
await draft(owner, 'FIXED_DEPOSIT')
console.log('Owner-only read state, CSRF, draft expiry, deduplicated reminders, and email preference passed.')

const retained = randomUUID()
const expiredEvent = randomUUID()
sql(`
INSERT INTO outbox_events ("Id","EventType","Status","Attempts","NextAttemptAt","CreatedAt","ProcessedAt","Payload","IdempotencyKey")
VALUES ('${expiredEvent}','SECURITY_EMAIL','PROCESSED',1,now(),now() - interval '40 days',now() - interval '31 days','{}','cleanup-${expiredEvent}'),
       ('${retained}','SECURITY_EMAIL','PROCESSED',1,now(),now() - interval '40 days',now() - interval '29 days','{}','cleanup-${retained}');
`)
assert.equal(sql("SELECT count(*) FROM outbox_events WHERE \"Status\" = 'PENDING';"), '0')
compose(['stop', 'mailpit'])
try {
  await register('notification-retry', false)
  const id = sql("SELECT \"Id\" FROM outbox_events WHERE \"Status\" = 'PENDING';")
  assert.match(id, /^[0-9a-f-]{36}$/)
  for (let attempt = 1; attempt <= 5; attempt++) {
    const expected = attempt === 5 ? `${attempt}:DEAD` : `${attempt}:PENDING`
    await until(() => sql(`SELECT "Attempts" || ':' || "Status" FROM outbox_events WHERE "Id" = '${id}';`) === expected,
      `Expected committed SMTP attempt ${attempt}`)
    if (attempt < 5) sql(`UPDATE outbox_events SET "NextAttemptAt" = now() WHERE "Id" = '${id}' AND "LeaseId" IS NULL;`)
  }
  assert.equal(sql(`SELECT "Payload" = '{}'::jsonb AND "LeaseId" IS NULL FROM outbox_events WHERE "Id" = '${id}';`), 't')
} finally {
  compose(['start', 'mailpit'])
}
await restartWorker()
await until(() => sql(`SELECT count(*) FROM outbox_events WHERE "Id" = '${expiredEvent}';`) === '0', 'Expected old processed mail cleanup')
assert.equal(sql(`SELECT count(*) FROM outbox_events WHERE "Id" = '${retained}';`), '1')
await register('notification-recovered')
await owner.post('/auth/step-up', 204, { password: ownerPassword })
const { secret } = await owner.post('/auth/mfa/setup', 200)
await owner.post('/auth/mfa/verify', 200, { code: totp(secret) })
const securityNotice = (await owner.send('/notifications', 200)).find((row) => row.type === 'MFA_ENABLED')
assert.equal(securityNotice?.entityType, 'ACCOUNT')
await until(async () => {
  const { messages } = await (await fetch(`${mailpit}/api/v1/messages?limit=100`)).json()
  return messages.some((message) => message.Subject === 'Authenticator enabled' && message.To.some((to) => to.Address === ownerEmail))
}, 'Security email must ignore the application update opt-out')
console.log('SMTP retry through the fifth failure, payload erasure, cleanup retention, and delivery after recovery passed.')
