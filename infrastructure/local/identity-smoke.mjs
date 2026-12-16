import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { Client, totp, waitForMailLink } from './acceptance-client.mjs'

const origin = process.argv[2] ?? 'http://localhost:8080'
const mailpit = process.argv[3] ?? 'http://localhost:8025'
const project = process.argv[4]
const run = randomBytes(5).toString('hex')
const customer = `customer-${run}@banking.test`
const changedEmail = `changed-${run}@banking.test`
const agent = `agent-${run}@banking.test`
const admin = `admin-${run}@banking.test`
const password = () => `Violet-delta-${randomBytes(16).toString('hex')}`

const linkFor = (recipient, subject) => waitForMailLink(mailpit, recipient, subject)

async function enroll(client, hasSession = false) {
  await client.send('/auth/me', hasSession ? 200 : 401)
  const { secret } = await client.post('/auth/mfa/setup', 200)
  const code = totp(secret)
  const verified = await client.post('/auth/mfa/verify', 200, { code })
  assert.equal(verified.status, 'authenticated')
  assert.equal(new Set(verified.recoveryCodes).size, 8)
  assert.equal((await client.send('/auth/me', 200)).mfaEnabled, true)
  return { secret, recovery: verified.recoveryCodes, used: code }
}

const customerBrowser = new Client(origin)
const firstPassword = password()
const registration = { fullName: 'Synthetic Portal Customer', email: customer, password: firstPassword, consent: true, policyVersion: '1.0' }
assert.equal((await customerBrowser.send('/auth/register', 400, { method: 'POST', body: registration })).code, 'CSRF_INVALID')
await customerBrowser.post('/auth/register', 400, { ...registration, password: 'password-password123' })
await customerBrowser.post('/auth/register', 202, registration)
await customerBrowser.post('/auth/register', 202, registration)
assert.equal((await customerBrowser.post('/auth/login', 401, { email: customer, password: firstPassword })).code, 'AUTH_INVALID')
const verification = await linkFor(customer, 'Verify your portal email')
await customerBrowser.post('/auth/verify-email', 204, { token: verification })
await customerBrowser.post('/auth/verify-email', 400, { token: verification })
assert.equal((await customerBrowser.post('/auth/login', 200, { email: customer, password: firstPassword })).role, 'Customer')
await customerBrowser.send('/admin/staff', 403)
await customerBrowser.send('/admin/audit-logs', 403)

const previousRefresh = new Client(origin, customerBrowser.cookies)
await customerBrowser.post('/auth/refresh', 200)
assert.equal((await previousRefresh.post('/auth/refresh', 401)).code, 'SESSION_UNAVAILABLE')
await customerBrowser.send('/auth/me', 401)

await customerBrowser.post('/auth/login', 200, { email: customer, password: firstPassword })
const otherSession = new Client(origin)
await otherSession.post('/auth/login', 200, { email: customer, password: firstPassword })
await customerBrowser.post('/auth/forgot-password', 202, { email: `unknown-${run}@banking.test` })
await customerBrowser.post('/auth/forgot-password', 202, { email: customer })
const reset = await linkFor(customer, 'Reset your portal password')
const secondPassword = password()
await customerBrowser.post('/auth/reset-password', 204, { token: reset, password: secondPassword })
await customerBrowser.post('/auth/reset-password', 400, { token: reset, password: secondPassword })
await otherSession.send('/auth/me', 401)
const rejection = await customerBrowser.post('/auth/login', 401, { email: customer, password: firstPassword })
const missing = await customerBrowser.post('/auth/login', 401, { email: `unknown-${run}@banking.test`, password: firstPassword })
assert.equal(rejection.code, missing.code)
await customerBrowser.post('/auth/login', 200, { email: customer, password: secondPassword })
await customerBrowser.post('/auth/change-email', 403, { email: changedEmail })
await customerBrowser.post('/auth/step-up', 204, { password: secondPassword })
await customerBrowser.post('/auth/change-email', 202, { email: changedEmail })
const change = await linkFor(changedEmail, 'Confirm your new portal email')
await customerBrowser.post('/auth/verify-email', 204, { token: change })
await customerBrowser.send('/auth/me', 401)
await customerBrowser.post('/auth/login', 200, { email: changedEmail, password: secondPassword })
await customerBrowser.post('/auth/mfa/setup', 403)
await customerBrowser.post('/auth/step-up', 204, { password: secondPassword })
const customerMfa = await enroll(customerBrowser, true)
await customerBrowser.post('/auth/logout', 204)
assert.equal((await customerBrowser.post('/auth/login', 200, { email: changedEmail, password: secondPassword })).status, 'mfa_required')
await customerBrowser.post('/auth/mfa/recovery', 200, { code: customerMfa.recovery[0] })
await customerBrowser.post('/auth/step-up', 204, { password: secondPassword, code: totp(customerMfa.secret, 1) })
await customerBrowser.post('/auth/mfa/disable', 204)
await customerBrowser.send('/auth/me', 401)
await customerBrowser.post('/auth/login', 200, { email: changedEmail, password: secondPassword })
assert.equal((await customerBrowser.send('/auth/me', 200)).mfaEnabled, false)
await customerBrowser.post('/auth/logout-all', 204)
await customerBrowser.send('/auth/me', 401)
for (let attempt = 0; attempt < 5; attempt++) {
  await customerBrowser.post('/auth/login', 401, { email: changedEmail, password: firstPassword })
}
await customerBrowser.post('/auth/login', 401, { email: changedEmail, password: secondPassword })
console.log('Customer registration, CSRF, secure cookies, email verification, refresh reuse, reset, email change, optional MFA, lockout, and revocation passed.')

const adminPassword = password()
const seedArgs = ['compose', ...(project ? ['--project-name', project] : []), 'run', '--rm', '--no-deps',
  '-e', 'Admin__Email', '-e', 'Admin__Password', 'api', '--seed-admin']
const seed = spawnSync('docker', seedArgs, { stdio: 'inherit', env: { ...process.env, Admin__Email: admin, Admin__Password: adminPassword } })
assert.equal(seed.status, 0, 'Bootstrap the first administrator in a clean acceptance database')

const adminBrowser = new Client(origin)
assert.equal((await adminBrowser.post('/auth/login', 200, { email: admin, password: adminPassword })).status, 'mfa_enrollment_required')
await adminBrowser.send('/admin/staff', 401)
const adminMfa = await enroll(adminBrowser)
assert.equal((await adminBrowser.send('/auth/me', 200)).verificationExpiresAt, null)
await adminBrowser.send('/me/profile', 403)
await adminBrowser.send('/applications', 403)
const invitation = { fullName: 'Synthetic Support Lead', email: agent, role: 'SupportAgent', team: 'Support', isLead: true }
await adminBrowser.post('/admin/staff', 403, invitation)
await adminBrowser.post('/auth/step-up', 401, { password: adminPassword, code: adminMfa.used })
await adminBrowser.post('/auth/step-up', 204, { password: adminPassword, code: totp(adminMfa.secret, 1) })
const verified = await adminBrowser.send('/auth/me', 200)
assert.equal(verified.recentlyVerified, true)
assert.ok(Date.parse(verified.verificationExpiresAt) > Date.now())
const adminRow = (await adminBrowser.send('/admin/staff', 200)).find((row) => row.email === admin)
assert.equal((await adminBrowser.post(`/admin/staff/${adminRow.id}/deactivate`, 409)).code, 'SELF_ADMIN_CHANGE')
await adminBrowser.post('/admin/staff', 202, invitation)
assert.equal((await adminBrowser.send('/admin/staff', 200)).find((row) => row.email === agent).status, 'INVITED')
const inviteToken = await linkFor(agent, 'Your portal staff invitation')
const agentBrowser = new Client(origin)
const agentPassword = password()
assert.equal((await agentBrowser.post('/auth/accept-invite', 200, { token: inviteToken, password: agentPassword })).status, 'mfa_enrollment_required')
await agentBrowser.post('/auth/accept-invite', 400, { token: inviteToken, password: agentPassword })
const agentMfa = await enroll(agentBrowser)
await agentBrowser.send('/me/profile', 403)
await agentBrowser.send('/applications', 403)
await agentBrowser.send('/admin/audit-logs', 403)
await agentBrowser.post('/auth/logout', 204)
assert.equal((await agentBrowser.post('/auth/login', 200, { email: agent, password: agentPassword })).status, 'mfa_required')
await agentBrowser.post('/auth/mfa/recovery', 200, { code: agentMfa.recovery[0] })
await agentBrowser.post('/auth/logout', 204)
await agentBrowser.post('/auth/login', 200, { email: agent, password: agentPassword })
await agentBrowser.post('/auth/mfa/recovery', 401, { code: agentMfa.recovery[0] })
await agentBrowser.post('/auth/mfa/recovery', 200, { code: agentMfa.recovery[1] })
const staff = await adminBrowser.send('/admin/staff', 200)
const invited = staff.find((row) => row.email === agent)
assert.ok(invited?.isLead && invited.isActive)
assert.equal(invited.status, 'ACTIVE')
await adminBrowser.post(`/admin/staff/${invited.id}/reset-mfa`, 204)
await agentBrowser.send('/auth/me', 401)
assert.equal((await agentBrowser.post('/auth/login', 200, { email: agent, password: agentPassword })).status, 'mfa_enrollment_required')
await enroll(agentBrowser)
await adminBrowser.post(`/admin/staff/${invited.id}/deactivate`, 204)
assert.equal((await adminBrowser.send('/admin/staff', 200)).find((row) => row.id === invited.id).status, 'DEACTIVATED')
await agentBrowser.send('/auth/me', 401)
await agentBrowser.post('/auth/login', 401, { email: agent, password: agentPassword })
await adminBrowser.post(`/admin/staff/${invited.id}/deactivate`, 204)
assert.equal((await adminBrowser.post(`/admin/staff/${invited.id}/reset-mfa`, 409)).code, 'STAFF_INACTIVE')

const cancelledEmail = `cancelled-${run}@banking.test`
await adminBrowser.post('/admin/staff', 202, { ...invitation, email: cancelledEmail, role: 'OpsReviewer', isLead: false })
const cancelledToken = await linkFor(cancelledEmail, 'Your portal staff invitation')
const pending = (await adminBrowser.send('/admin/staff', 200)).find((row) => row.email === cancelledEmail)
assert.equal(pending.status, 'INVITED')
await adminBrowser.post(`/admin/staff/${pending.id}/deactivate`, 204)
assert.equal((await adminBrowser.send('/admin/staff', 200)).find((row) => row.id === pending.id).status, 'DEACTIVATED')
await new Client(origin).post('/auth/accept-invite', 400, { token: cancelledToken, password: password() })
const audit = await adminBrowser.send('/admin/audit-logs?pageSize=100', 200)
for (const action of ['AUTHORIZATION_DENIED', 'STAFF_INVITED', 'STAFF_MFA_RESET', 'STAFF_DEACTIVATED', 'REFRESH_REUSE_DETECTED', 'ACCOUNT_LOCKED']) {
  assert.ok(audit.some((entry) => entry.action === action), `Expected audit action ${action}`)
}
assert.ok(audit.every((entry) => !Object.hasOwn(entry, 'ipAddress') && !Object.hasOwn(entry, 'rowHash')))
assert.equal(audit.filter((entry) => entry.action === 'STAFF_DEACTIVATED' && entry.entityId === invited.id).length, 1)
console.log('Staff invite, mandatory MFA, recovery code reuse, step-up, audit, MFA reset, and immediate deactivation passed.')

const limitBrowser = new Client(origin)
let limited = false
for (let attempt = 0; attempt < 8; attempt++) {
  const { token } = await limitBrowser.send('/auth/csrf', 200)
  const response = await fetch(`${origin}/api/v1/auth/register`, { method: 'POST', signal: AbortSignal.timeout(12_000), headers: {
    'Content-Type': 'application/json', 'X-CSRF-Token': token,
    Cookie: [...limitBrowser.cookies].map(([key, value]) => `${key}=${value}`).join('; '),
  }, body: JSON.stringify({ ...registration, consent: false }) })
  if (response.status === 429) { limited = true; break }
  assert.equal(response.status, 400)
}
assert.ok(limited, 'The registration rate limit returned 429')
console.log('Registration rate limiting passed.')
