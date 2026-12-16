import assert from 'node:assert/strict'
import { randomBytes, randomInt, randomUUID } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { setTimeout as pause } from 'node:timers/promises'
import { Client, waitForMailLink } from './acceptance-client.mjs'

const origin = process.argv[2] ?? 'http://localhost:8080'
const mailpit = process.argv[3] ?? 'http://localhost:8025'
const run = randomBytes(5).toString('hex')
const publicBrowser = new Client(origin)
const catalogue = await publicBrowser.send('/products', 200)
const credit = catalogue.find((product) => product.code === 'CREDIT_CARD')
const savings = catalogue.find((product) => product.code === 'SAVINGS_ACCOUNT')
const deposit = catalogue.find((product) => product.code === 'FIXED_DEPOSIT')
assert.ok(credit && savings && deposit)
await publicBrowser.send('/applications', 401)

async function customer(label) {
  const browser = new Client(origin)
  const email = `${label}-${run}@banking.test`
  const password = `Violet-delta-${randomBytes(16).toString('hex')}`
  await browser.post('/auth/register', 202, { fullName: 'Fictional KYC customer', email, password, consent: true, policyVersion: '1.0' })
  const token = await waitForMailLink(mailpit, email, 'Verify your portal email')
  await browser.post('/auth/verify-email', 204, { token })
  await browser.post('/auth/login', 200, { email, password })
  return { browser, email }
}

const [first, second] = await Promise.all([customer('application-a'), customer('application-b')])
const browser = first.browser
const create = { commandId: randomUUID(), productId: credit.id, formData: {} }
const created = await browser.post('/applications', 201, create)
const app = `/applications/${created.id}`
assert.match(created.referenceNo, /^APP-\d{4}-\d{6,}$/)
assert.equal(created.status, 'DRAFT')
assert.equal(created.history.length, 1)
assert.equal((await browser.post('/applications', 201, create)).id, created.id)
assert.equal((await browser.post('/applications', 409, { ...create, commandId: randomUUID() })).code, 'ACTIVE_APPLICATION_EXISTS')
assert.equal((await browser.post('/applications', 409, { ...create, formData: { tier: 'Gold' } })).code, 'COMMAND_REUSED')
const racingDrafts = await Promise.all([0, 1].map(() => browser.post('/applications', [201, 409], {
  commandId: randomUUID(), productId: deposit.id, formData: {},
})))
assert.equal(racingDrafts.filter((result) => result.id).length, 1)
assert.equal(racingDrafts.filter((result) => result.code === 'ACTIVE_APPLICATION_EXISTS').length, 1)
await second.browser.send(app, 404)
await second.browser.send(`${app}/documents`, 404)
assert.deepEqual(await second.browser.send('/applications', 200), [])
await browser.post(`${app}/submit`, 400, { commandId: randomUUID(), rowVersion: created.rowVersion })

const update = { commandId: randomUUID(), rowVersion: created.rowVersion, formData: { tier: 'Gold' } }
const updated = await browser.mutate('PUT', app, 200, update)
assert.equal(updated.rowVersion, created.rowVersion + 1)
assert.equal((await browser.mutate('PUT', app, 200, update)).rowVersion, updated.rowVersion)
assert.equal((await browser.mutate('PUT', app, 409, { ...update, commandId: randomUUID() })).code, 'APPLICATION_CHANGED')
assert.ok((await browser.send('/applications', 200)).some((entry) => entry.id === created.id))
const submit = { commandId: randomUUID(), rowVersion: updated.rowVersion }
assert.equal((await browser.post(`${app}/submit`, 409, submit)).code, 'PROFILE_INCOMPLETE')

const letters = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ'
const pan = `ZZZ${letters[randomInt(26)]}${letters[randomInt(26)]}${String(randomInt(10000)).padStart(4, '0')}Z`
const profile = {
  fullName: 'Fictional KYC customer', dateOfBirth: '1990-04-15', mobile: '9000000000', addressLine1: '100 Fictional Lane', city: 'Pune',
  state: 'Maharashtra', pinCode: '411001', pan, employmentType: 'Salaried', annualIncomeInr: '125000.25',
}
await browser.mutate('PUT', '/me/profile', 200, { ...profile, dateOfBirth: `${new Date().getUTCFullYear() - 15}-01-01` })
assert.equal((await browser.post(`${app}/submit`, 409, submit)).code, 'AGE_NOT_ELIGIBLE')
await browser.mutate('PUT', '/me/profile', 200, profile)
assert.equal((await browser.post(`${app}/submit`, 409, submit)).code, 'KYC_PENDING')

const samples = await browser.send('/kyc/samples', 200)
assert.ok(['identity-proof', 'address-original', 'address-replacement', 'income-proof', 'account-statement', 'training-unreadable'].every(id => samples.some(sample => sample.id === id)))
const proof = samples.find((sample) => sample.id === 'synthetic-proof')
const png = samples.find((sample) => sample.contentType === 'image/png')
const jpeg = samples.find((sample) => sample.contentType === 'image/jpeg')
assert.ok(proof && png && jpeg)
const normalBytes = new Uint8Array(await (await fetch(`${origin}${proof.url}`)).arrayBuffer())
const ownerProof = { commandId: randomUUID(), documentType: 'PAN_CARD', sampleId: proof.id, sizeBytes: proof.sizeBytes, contentType: proof.contentType }
await browser.post(`${app}/documents`, 400, { ...ownerProof, sizeBytes: 5 * 1024 * 1024 + 1 })
await browser.post(`${app}/documents`, 400, { ...ownerProof, contentType: 'text/plain' })
await browser.post(`${app}/documents`, 400, { ...ownerProof, sampleId: 'unknown-sample' })
await browser.post(`${app}/documents`, 400, { ...ownerProof, documentType: 'PHOTO' })
const prepared = await browser.post(`${app}/documents`, 201, ownerProof)
assert.equal((await browser.post(`${app}/documents`, 201, ownerProof)).document.id, prepared.document.id)
const finish = `${app}/documents/${prepared.document.id}/complete`
const completion = { commandId: randomUUID() }
await second.browser.post(finish, 404, completion)
assert.equal((await browser.post(finish, 409, completion)).code, 'UPLOAD_NOT_FOUND')

async function upload(issued, bytes, overrideType) {
  const data = new FormData()
  for (const [key, value] of Object.entries(issued.upload.fields)) data.append(key, key.toLowerCase() === 'content-type' && overrideType ? overrideType : value)
  data.append('file', new Blob([bytes], { type: issued.document.contentType }), issued.document.originalFilename)
  return fetch(issued.upload.url, { method: 'POST', headers: { Origin: origin }, body: data, redirect: 'error', signal: AbortSignal.timeout(10_000) })
}

assert.equal(new URL(prepared.upload.url).hostname, 'localhost')
const expiration = new Date(prepared.upload.expiresAt).getTime() - Date.now()
assert.ok(expiration > 260_000 && expiration <= 300_000)
assert.ok(!(await upload(prepared, new Uint8Array(normalBytes.length + 1))).ok)
assert.ok(!(await upload(prepared, normalBytes, 'text/plain')).ok)
const cors = await fetch(prepared.upload.url, { method: 'OPTIONS', headers: { Origin: 'http://unlisted.test', 'Access-Control-Request-Method': 'POST' } })
assert.notEqual(cors.headers.get('access-control-allow-origin'), 'http://unlisted.test')
const initialUpload = await upload(prepared, normalBytes)
assert.equal(initialUpload.status, 204, 'Signed upload reaches the configured MinIO endpoint')
assert.equal(initialUpload.headers.get('access-control-allow-origin'), origin)
const privateResponse = await fetch(`${prepared.upload.url.replace(/\/$/, '')}/${prepared.upload.fields.key}`)
assert.ok([403, 404].includes(privateResponse.status), 'Quarantine is private even when the object key is known')
assert.equal((await browser.post(finish, 202, completion)).status, 'SCANNING')
const altered = normalBytes.slice()
altered[0] ^= 1
assert.ok((await upload(prepared, altered)).ok, 'A later write creates a new quarantine version')
await browser.post(finish, 202, completion)

async function checked(path, id, status, reason = null) {
  for (let attempt = 0; attempt < 40; attempt++) {
    const items = await browser.send(`${path}/documents`, 200, { retryLimited: true })
    const item = items.find((item) => item.id === id)
    if (item && ['CLEAN', 'BLOCKED'].includes(item.status)) {
      assert.equal(item.status, status, `Scan terminal status for ${id}`)
      assert.equal(item.scanReasonCode, reason)
      return item
    }
    await pause(1_500)
  }
  throw new Error('Document did not reach a scan verdict in time')
}

async function attach(path, type, sample, bytes) {
  const prepared = await browser.post(`${path}/documents`, 201, { commandId: randomUUID(), documentType: type,
    sampleId: sample.id, sizeBytes: bytes.length, contentType: sample.contentType })
  assert.equal((await upload(prepared, bytes)).status, 204)
  await browser.post(`${path}/documents/${prepared.document.id}/complete`, 202, { commandId: randomUUID() })
  return prepared.document
}

const address = await attach(app, 'ADDRESS_PROOF', proof, normalBytes)
const income = await attach(app, 'INCOME_PROOF', proof, normalBytes)
await checked(app, prepared.document.id, 'CLEAN')
await checked(app, address.id, 'CLEAN')
await checked(app, income.id, 'CLEAN')
const submitted = await browser.post(`${app}/submit`, 200, submit)
assert.equal(submitted.status, 'SUBMITTED')
assert.equal(submitted.kycPending, false)
assert.equal(submitted.profile.maskedPan, `******${pan.slice(-4)}`)
assert.deepEqual(submitted.history.map((entry) => entry.toStatus), ['DRAFT', 'SUBMITTED'])
assert.equal((await browser.post(`${app}/submit`, 200, submit)).rowVersion, submitted.rowVersion)
await browser.post(`${app}/submit`, 409, { ...submit, commandId: randomUUID() })
await browser.mutate('PUT', '/me/profile', 200, { ...profile, fullName: 'Changed fictional profile' })
assert.equal((await browser.send(app, 200)).profile.fullName, profile.fullName)
await browser.mutate('DELETE', `${app}/documents/${address.id}?commandId=${randomUUID()}`, 409)
console.log('Drafts, ownership, idempotency, stale writes, KYC submission guard, immutable scan, low-income review path, and protected profile snapshot passed.')

const negative = await browser.post('/applications', 201, { commandId: randomUUID(), productId: savings.id, formData: { variant: 'Standard' } })
const otherApp = `/applications/${negative.id}`
const testPath = (filename) => new URL(`../../backend/src/Banking.Api/DemoAcceptance/${filename}`, import.meta.url)
const bad = await attach(otherApp, 'PAN_CARD', { id: 'acceptance-bad-type', contentType: 'application/pdf' }, await readFile(testPath('wrong-type.pdf')))
await checked(otherApp, bad.id, 'BLOCKED', 'TYPE_MISMATCH')
const active = await attach(otherApp, 'PAN_CARD', { id: 'acceptance-active', contentType: 'application/pdf' }, await readFile(testPath('active-policy.pdf')))
await checked(otherApp, active.id, 'BLOCKED', 'ACTIVE_CONTENT')
const eicar = Buffer.from('X5O!P%@AP[4\\PZX54(P^)7CC)7}$' + 'EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*', 'ascii')
const antivirus = await attach(otherApp, 'PAN_CARD', { id: 'acceptance-antivirus', contentType: 'application/pdf' }, eicar)
await checked(otherApp, antivirus.id, 'BLOCKED', 'MALWARE')
const history = await browser.send(`${otherApp}/documents`, 200)
assert.deepEqual(history.map((item) => [item.attemptNo, item.isCurrent, item.status]), [[3, true, 'BLOCKED'], [2, false, 'SUPERSEDED'], [1, false, 'SUPERSEDED']])
await browser.mutate('DELETE', `${otherApp}/documents/${antivirus.id}?commandId=${randomUUID()}`, 204)
assert.equal((await browser.post(`${otherApp}/documents`, 409, { ...ownerProof, commandId: randomUUID() })).code, 'DOCUMENT_ATTEMPTS_EXHAUSTED')

const firstPhoto = await attach(otherApp, 'PHOTO', png, new Uint8Array(await (await fetch(`${origin}${png.url}`)).arrayBuffer()))
await checked(otherApp, firstPhoto.id, 'CLEAN')
const secondPhoto = await attach(otherApp, 'PHOTO', jpeg, new Uint8Array(await (await fetch(`${origin}${jpeg.url}`)).arrayBuffer()))
await checked(otherApp, secondPhoto.id, 'CLEAN')
assert.equal((await browser.send(`${otherApp}/documents`, 200)).find((item) => item.id === firstPhoto.id).status, 'SUPERSEDED')

await browser.post(`${app}/withdraw`, 400, { commandId: randomUUID(), rowVersion: submitted.rowVersion, confirmed: false })
const withdrawal = { commandId: randomUUID(), rowVersion: submitted.rowVersion, confirmed: true }
assert.equal((await browser.post(`${app}/withdraw`, 200, withdrawal)).status, 'WITHDRAWN')
assert.equal((await browser.post(`${app}/withdraw`, 200, withdrawal)).history.length, 3)
const replacement = await browser.post('/applications', 201, { ...create, commandId: randomUUID() })
assert.notEqual(replacement.id, created.id)

const notices = await browser.send('/notifications?pageSize=100', 200)
assert.equal(notices.filter((row) => row.entityId === created.id && row.type === 'APPLICATION_SUBMITTED').length, 1)
assert.equal(notices.filter((row) => row.entityId === negative.id && row.type === 'DOCUMENT_BLOCKED').length, 3)
assert.deepEqual(await second.browser.send('/notifications', 200), [])
let submittedNudge = false
for (let attempt = 0; attempt < 35 && !submittedNudge; attempt++) {
  const inbox = await fetch(`${mailpit}/api/v1/messages?limit=100`, { signal: AbortSignal.timeout(5000) })
  assert.equal(inbox.status, 200)
  const { messages } = await inbox.json()
  for (const message of messages.filter((row) => row.Subject === 'An update is available in the banking portal' &&
    row.To.some((recipient) => recipient.Address === first.email))) {
    const response = await fetch(`${mailpit}/api/v1/message/${message.ID}`, { signal: AbortSignal.timeout(5000) })
    const { Text } = await response.json()
    if (Text.includes(submitted.referenceNo)) {
      assert.ok(Text.includes(`${origin}${app}`))
      assert.doesNotMatch(Text, /approved|rejected|submitted|gold|income/i)
      submittedNudge = true
      break
    }
  }
  if (!submittedNudge) await pause(1_000)
}
assert.ok(submittedNudge, 'Mailpit received a content-free update nudge for the submitted application')
console.log('Signed POST restrictions, PDF/PNG/JPEG scans, active-content and type blocking, live ClamAV detection, attempt history, confirmations, and scoped updates passed.')
