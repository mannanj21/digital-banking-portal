import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { createHash, randomBytes } from 'node:crypto'
import { mkdir, open, readFile, rename, unlink, writeFile } from 'node:fs/promises'
import { join } from 'node:path'
import { setTimeout as pause } from 'node:timers/promises'
import { Client, totp, waitForMailLink } from './acceptance-client.mjs'

const [project, origin, mailpit, storage] = process.argv.slice(2)
assert.match(project ?? '', /^banking-portal-demo-[a-z0-9-]+$/)
assert.match(origin ?? '', /^http:\/\/localhost:\d+$/)
assert.match(mailpit ?? '', /^http:\/\/localhost:\d+$/)
assert.ok(storage === undefined || storage === '--mumbai-s3', 'Unsupported demo storage target')

function compose(args, options = {}) {
  const result = spawnSync('docker', ['compose', '--project-name', project, ...args],
    { encoding: 'utf8', timeout: 90_000, ...options })
  assert.equal(result.status, 0, `Compose ${args[0]} failed`)
  return result.stdout.trim()
}

function sql(statement) {
  return compose(['exec', '-T', 'postgres', 'psql', '-U', 'postgres', '-d', 'banking_portal', '-XqAt', '-v', 'ON_ERROR_STOP=1'],
    { input: statement })
}

assert.equal(compose(['port', 'api', '8080']), `127.0.0.1:${new URL(origin).port}`)
assert.equal(compose(['port', 'mailpit', '8025']), `127.0.0.1:${new URL(mailpit).port}`)
assert.equal(compose(['exec', '-T', 'api', 'printenv', 'Assistant__Provider']), 'Mock')
assert.equal(compose(['exec', '-T', 'api', 'printenv', 'Storage__EnableAcceptanceSamples']), 'true')
const hostedQuarantine = storage === '--mumbai-s3'
  ? compose(['exec', '-T', 'api', 'printenv', 'Storage__QuarantineBucket'])
  : null
if (hostedQuarantine !== null) assert.match(hostedQuarantine, /^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]$/)
const directory = join('.artifacts', 'demo', project)
await mkdir(directory, { recursive: true, mode: 0o700 })
const lockPath = join(directory, 'seed.lock')
const lock = await open(lockPath, 'wx', 0o600)
const vaultPath = join(directory, 'accounts.json')
const browser = () => new Client(origin, undefined, { retryLimited: true })
const email = (name) => `${name}@demo.banking.test`
const guided = project.endsWith('-guided')
const staff = guided ? [['agent-one', 'SupportAgent', true], ['reviewer-one', 'OpsReviewer', false]] : [
  ['agent-one', 'SupportAgent', false], ['agent-two', 'SupportAgent', false],
  ['support-lead', 'SupportAgent', true], ['reviewer-one', 'OpsReviewer', false], ['reviewer-two', 'OpsReviewer', false],
]
const customers = Array.from({ length: guided ? 1 : 20 }, (_, i) => `customer-${String(i + 1).padStart(2, '0')}`)
const identities = ['admin', ...staff.map(([name]) => name), ...customers]
const account = (name) => credentials[email(name)]
let credentials

const command = (key, state, fields = {}) => {
  const hash = createHash('sha256').update(`banking-demo-v1:${key}`).digest('hex')
  return { commandId: `${hash.slice(0, 8)}-${hash.slice(8, 12)}-4${hash.slice(13, 16)}-8${hash.slice(17, 20)}-${hash.slice(20, 32)}`,
    ...(state ? { rowVersion: state.rowVersion } : {}), ...fields }
}

async function saveCredentials() {
  await writeFile(vaultPath + '.tmp', JSON.stringify(credentials, null, 2) + '\n', { mode: 0o600 })
  await rename(vaultPath + '.tmp', vaultPath)
}

async function until(probe, message, interval = 1_000, attempts = 40) {
  for (let i = 0; i < attempts; i++) {
    const result = await probe()
    if (result) return result
    await pause(interval)
  }
  throw new Error(message)
}

async function login(actor, name, challenge) {
  const stored = account(name)
  const { status } = challenge ?? await actor.post('/auth/login', 200, { email: email(name), password: stored.password })
  if (status === 'authenticated') return
  if (status === 'mfa_enrollment_required') {
    stored.authenticator = (await actor.post('/auth/mfa/setup', 200)).secret
    await saveCredentials()
  } else {
    assert.equal(status, 'mfa_required')
  }
  assert.ok(stored.authenticator, 'The demo account requires its saved authenticator')
  await actor.post('/auth/mfa/verify', 200, { code: totp(stored.authenticator) })
}

async function setupAccounts() {
  compose(['run', '--rm', '--no-deps', '-e', 'Admin__Email', '-e', 'Admin__Password', 'api', '--seed-admin'],
    { env: { ...process.env, Admin__Email: email('admin'), Admin__Password: account('admin').password } })
  const admin = browser()
  await login(admin, 'admin')
  const bootstrap = account('admin')
  await admin.post('/auth/step-up', 204, { password: bootstrap.password, code: totp(bootstrap.authenticator, 1) })
  const roster = await admin.send('/admin/staff?pageSize=100', 200)
  const staffClients = []
  for (const [name, role, isLead] of staff) {
    const address = email(name)
    const prior = roster.find((row) => row.email === address)
    const person = browser()
    if (!prior) {
      await admin.post('/admin/staff', 202, { fullName: guided ? (isLead ? 'Asha Rao' : 'Dev Shah') : `Fictional ${name.replaceAll('-', ' ')}`,
        email: address, role, isLead, team: role === 'OpsReviewer' ? 'Operations' : 'Support' })
    }
    const challenge = prior?.isActive ? undefined : await person.post('/auth/accept-invite', 200, {
      password: account(name).password, token: await waitForMailLink(mailpit, address, 'Your portal staff invitation'),
    })
    await login(person, name, challenge)
    staffClients.push(person)
  }
  return staffClients
}

async function setupCustomer(name, index, verified) {
  const actor = browser()
  const address = email(name)
  const fullName = guided ? 'Mira Shah' : `Fictional Demo Customer ${index + 1}`
  const password = account(name).password
  if (!verified.has(address)) {
    await actor.post('/auth/register', 202, { email: address, password, fullName, consent: true, policyVersion: '1.0' })
    await actor.post('/auth/verify-email', 204, { token: await waitForMailLink(mailpit, address, 'Verify your portal email') })
  }
  await login(actor, name)
  const profile = await actor.send('/me/profile', 200)
  if (!profile.isComplete) {
    await actor.mutate('PUT', '/me/profile', 200, { fullName, dateOfBirth: '1990-04-15', mobile: '9000000000',
      addressLine1: `${index + 1} Fictional Lane`, city: 'Pune', state: 'Maharashtra', pinCode: '411001',
      pan: `ZZZZZ${String(8701 + index)}Z`, employmentType: 'Salaried', annualIncomeInr: '480000.00' })
  }
  return actor
}

const productPlans = {
  CREDIT_CARD: { formData: { tier: 'Gold' }, types: ['PAN_CARD', 'ADDRESS_PROOF', 'INCOME_PROOF'] },
  SAVINGS_ACCOUNT: { formData: { variant: 'Standard' }, types: ['PAN_CARD', 'ADDRESS_PROOF', 'PHOTO'] },
  FIXED_DEPOSIT: { formData: { amountInr: 50_000, tenureMonths: 12 }, types: ['PAN_CARD', 'ADDRESS_PROOF'] },
  PERSONAL_LOAN: { formData: { amountInr: 75_000, tenureMonths: 24, purpose: 'Education' }, types: ['PAN_CARD', 'ADDRESS_PROOF'] },
}

async function fixtures(actor) {
  const samples = await actor.send('/kyc/samples', 200)
  const files = await Promise.all(['synthetic-proof', 'synthetic-photo-png'].map(async (sampleId) => {
    const sample = samples.find((item) => item.id === sampleId)
    const response = await fetch(origin + sample.url, { signal: AbortSignal.timeout(10_000) })
    assert.ok(response.ok)
    return { sampleId, contentType: sample.contentType, bytes: await response.arrayBuffer() }
  }))
  const blocked = await readFile(new URL('../../backend/src/Banking.Api/DemoAcceptance/wrong-type.pdf', import.meta.url))
  return { proof: files[0], photo: files[1], blocked: { sampleId: 'acceptance-bad-type', contentType: 'application/pdf', bytes: blocked } }
}

async function attach(actor, path, documentType, file, prior, target) {
  if (prior && [target, 'SCANNING'].includes(prior.status)) return
  assert.ok(!prior || ['UPLOADING', 'BLOCKED'].includes(prior.status), 'Unexpected existing demo document state')
  const prepare = (attempt, expected) => actor.post(path + '/documents', expected, command(
    `${path}:${documentType}:${attempt}`, null,
    { documentType, sampleId: file.sampleId, contentType: file.contentType, sizeBytes: file.bytes.byteLength },
  ))
  const attempt = prior?.status === 'UPLOADING' ? prior.attemptNo : (prior?.attemptNo ?? 0) + 1
  let prepared = await prepare(attempt, [201, 409])
  if (prepared.code === 'UPLOAD_EXPIRED' && prior?.status === 'UPLOADING') {
    prepared = await prepare(attempt + 1, 201)
  }
  assert.ok(prepared.upload, `Could not prepare the demo upload (${prepared.code ?? 'unknown'})`)
  const { document, upload } = prepared
  const data = new FormData()
  for (const [name, value] of Object.entries(upload.fields)) data.append(name, value)
  data.append('file', new Blob([file.bytes], { type: file.contentType }), document.originalFilename)
  const destination = new URL(upload.url)
  if (hostedQuarantine === null) {
    assert.equal(destination.hostname, 'localhost')
  } else {
    assert.equal(destination.origin, 'https://s3.ap-south-1.amazonaws.com')
    assert.equal(destination.pathname.replace(/\/$/, ''), `/${hostedQuarantine}`)
  }
  assert.equal((await fetch(upload.url, { method: 'POST', body: data,
    headers: hostedQuarantine === null ? { Origin: origin } : undefined,
    redirect: 'error', signal: AbortSignal.timeout(15_000) })).status, 204)
  await actor.post(`${path}/documents/${document.id}/complete`, 202, command(`complete:${document.id}`))
}

async function application(actor, reviewer, products, files, productCode, destination, key, limited = false) {
  const product = products.find((item) => item.code === productCode)
  const { formData, types } = productPlans[productCode]
  const current = (await actor.send('/applications', 200)).find((item) => item.productId === product.id) ??
    await actor.post('/applications', 201, command(key, null, { productId: product.id, formData }))
  const path = `/applications/${current.id}`
  let app = await actor.send(path, 200)
  if (app.status === 'DRAFT' && destination === 'WITHDRAWN') {
    app = await actor.post(path + '/withdraw', 200, command(`${key}:withdraw`, app, { confirmed: true }))
  } else if (app.status === 'DRAFT' && !['EMPTY', 'EXPIRED'].includes(destination)) {
    const required = limited ? types.slice(0, 1) : types
    const prior = await actor.send(path + '/documents', 200)
    const target = destination === 'BLOCKED' ? 'BLOCKED' : 'CLEAN'
    for (const type of required) {
      const file = destination === 'BLOCKED' ? files.blocked : type === 'PHOTO' ? files.photo : files.proof
      await attach(actor, path, type, file, prior.find((doc) => doc.documentType === type && doc.isCurrent), target)
    }
    await until(async () => (await actor.send(path + '/documents', 200)).filter((doc) => doc.isCurrent && doc.status === target).length === required.length,
      `Scan did not reach ${target} for ${key}`)
    if (!['DRAFT', 'BLOCKED'].includes(destination)) {
      app = await actor.post(path + '/submit', 200, command(`${key}:submit`, await actor.send(path, 200)))
    }
  }
  if (['UNDER_REVIEW', 'INFO_REQUESTED', 'APPROVED', 'REJECTED'].includes(destination) && app.status === 'SUBMITTED') {
    app = await reviewer.post('/review' + path + '/claim', 200, command(`${key}:claim`, app))
  }
  if (app.status === 'UNDER_REVIEW' && ['APPROVED', 'REJECTED', 'INFO_REQUESTED'].includes(destination)) {
    const review = '/review' + path
    app = await reviewer.send(review, 200)
    if (destination === 'APPROVED') {
      for (const doc of app.documents.filter((item) => item.status === 'CLEAN')) {
        app = await reviewer.post(`/review/documents/${doc.id}/verify`, 200, command(`${key}:verify:${doc.id}`, app))
      }
    }
    if (destination === 'INFO_REQUESTED') {
      const address = app.documents.find((item) => item.documentType === 'ADDRESS_PROOF')
      if (address.status === 'CLEAN') {
        app = await reviewer.post(`/review/documents/${address.id}/reject`, 200,
          command(`${key}:reject-document`, app, { reasonCode: 'UNREADABLE' }))
      }
      app = await reviewer.post(review + '/request-info', 200, command(`${key}:information`, app, {
        message: 'Please replace the unreadable address proof.', requestedFields: [], requestedDocumentTypes: ['ADDRESS_PROOF'],
      }))
    } else {
      app = await reviewer.post(review + '/decision', 200, command(`${key}:decision`, app, {
        decision: destination, ...(destination === 'REJECTED' ? { reasonCode: 'IDENTITY_MISMATCH' } : {}),
      }))
    }
  }
  return app
}

const categories = ['APPLICATION_STATUS', 'KYC_DOCUMENTS', 'PRODUCT_QUERY', 'PROFILE_ACCOUNT', 'COMPLAINT', 'TECHNICAL_ISSUE', 'FRAUD_SECURITY']

async function ticket(owner, agent, category, index, applicationId, sample) {
  const key = `ticket-${index}`
  const subject = sample?.subject ?? `Fictional Support Case ${index + 1}`
  const existing = (await owner.send('/tickets', 200)).find((row) => row.subject === subject)
  const created = existing ?? await owner.post('/tickets', 201, command(key, null, {
    subject, message: sample?.message ?? 'I have a question about this fictional portal scenario.', category, applicationId,
  }))
  const path = `/tickets/${created.id}`
  const agentPath = '/agent' + path
  let detail = await owner.send(path, 200)
  const messages = detail.messages.length
  const destination = sample ? 'OPEN' : ['IN_PROGRESS', 'WAITING_ON_CUSTOMER', 'RESOLVED', 'CLOSED'][index % 4]
  if (!sample && detail.status === 'OPEN') {
    detail = await agent.post(agentPath + '/claim', 200, command(`${key}:claim`, detail))
  }
  const bodies = [
    'Thanks for reporting this synthetic example. We can review it here.',
    'Thanks. This follow-up is part of the fictional case.',
    'I have reviewed the available fictional details.',
  ]
  if (index === 1) bodies.unshift('I have one additional synthetic detail.', 'The example uses fictional information.', 'Please let me know the next step.')
  for (let step = messages; !sample && step <= bodies.length; step++) {
    const customer = step % 2 === 0 && step !== bodies.length
    detail = await (customer ? owner : agent).post((customer ? path : agentPath) + '/messages', 200,
      command(`${key}:message:${step}`, detail, { body: bodies[step - 1],
        requestInformation: step === bodies.length && destination === 'WAITING_ON_CUSTOMER' }))
  }
  if (!sample && detail.status === 'IN_PROGRESS') {
    if (index === 8 || index === 12) {
      const priority = index === 12 ? 'LOW' : 'HIGH'
      if ((await agent.send(agentPath, 200)).priority !== priority) {
        detail = await agent.mutate('PATCH', agentPath, 200, command(`${key}:priority`, detail, { operation: 'priority', priority }))
      }
    }
    if (['RESOLVED', 'CLOSED'].includes(destination)) {
      detail = await agent.mutate('PATCH', agentPath, 200, command(`${key}:resolve`, detail, { operation: 'resolve' }))
    }
  }
  if (destination === 'CLOSED' && detail.status === 'RESOLVED') {
    await owner.post(path + '/close', 200, command(`${key}:close`, detail, { confirmed: true }))
  }
  return created.id
}

function verifySeed() {
  const result = JSON.parse(sql(`SELECT json_build_object(
    'staff', (SELECT count(*) FROM staff_profiles),
    'customers', (SELECT count(*) FROM identity_users WHERE "Email" LIKE 'customer-%@demo.banking.test'),
    'applications', (SELECT count(*) FROM applications),
    'documents', (SELECT count(*) FROM documents WHERE "IsCurrent"),
    'tickets', (SELECT count(*) FROM tickets),
    'messages', (SELECT count(*) FROM ticket_messages),
    'products', (SELECT count(*) FROM products));`))
  assert.deepEqual(result, { staff: 6, customers: 20, applications: 35, documents: 80, tickets: 30, messages: 120, products: 4 })
  const sets = [
    ['applications', 'Status', ['APPROVED', 'DRAFT', 'EXPIRED', 'INFO_REQUESTED', 'REJECTED', 'SUBMITTED', 'UNDER_REVIEW', 'WITHDRAWN']],
    ['documents', 'Status', ['BLOCKED', 'CLEAN', 'REJECTED', 'VERIFIED']],
    ['tickets', 'Status', ['CLOSED', 'IN_PROGRESS', 'OPEN', 'RESOLVED', 'WAITING_ON_CUSTOMER']],
    ['tickets', 'Priority', ['0', '1', '2', '3']],
    ['tickets', 'Category', categories],
  ]
  for (const [table, column, states] of sets) {
    const found = sql(`SELECT DISTINCT "${column}" FROM ${table};`).split(/\r?\n/)
    assert.ok(states.every((state) => found.includes(state)), `Expected ${table} ${column} coverage. Found ${found.join(', ')}.`)
  }
  assert.equal(sql(`SELECT EXISTS (SELECT 1 FROM ticket_sla_cycles WHERE "FirstBreachedAt" IS NOT NULL)
    AND EXISTS (SELECT 1 FROM ticket_sla_cycles WHERE "PausedAt" IS NOT NULL);`), 't', 'Expected breached and paused SLA scenarios')
  return result
}

try {
  try {
    credentials = JSON.parse(await readFile(vaultPath, 'utf8'))
  } catch (error) {
    if (error.code !== 'ENOENT') throw error
    assert.equal(sql('SELECT count(*) FROM identity_users;'), '0', 'A first seed requires an empty demo database')
    credentials = Object.fromEntries(identities.map((name) => [email(name), { password: `Fable-Delta-${randomBytes(18).toString('hex')}` }]))
    await saveCredentials()
  }
  const donePath = join(directory, 'seed-complete.json')
  let previous
  try {
    previous = JSON.parse(await readFile(donePath, 'utf8'))
  } catch (error) {
    if (error.code !== 'ENOENT') throw error
  }
  if (guided && previous) {
    assert.equal(sql('SELECT count(*) FROM staff_profiles;'), '3')
    console.log('Guided accounts are ready.')
  } else if (guided) {
    const [agent, reviewer] = await setupAccounts()
    const verified = new Set(sql('SELECT "Email" FROM identity_users WHERE "EmailConfirmed";').split(/\r?\n/))
    const owner = await setupCustomer(customers[0], 0, verified)
    const products = await owner.send('/products', 200)
    const files = await fixtures(owner)
    await application(owner, reviewer, products, files, 'CREDIT_CARD', 'INFO_REQUESTED', 'guided-card')
    await application(owner, reviewer, products, files, 'FIXED_DEPOSIT', 'REJECTED', 'guided-deposit')
    await application(owner, reviewer, products, files, 'SAVINGS_ACCOUNT', 'EMPTY', 'guided-savings')
    assert.equal((await owner.send('/applications', 200)).length, 3)
    assert.ok(await agent.send('/agent/tickets', 200))
    await writeFile(donePath, JSON.stringify({ guided: true }) + '\n', { mode: 0o600 })
    console.log('Guided workspace ready. Four accounts, three applications. Local credentials:', directory)
  } else if (previous) {
    assert.deepEqual(verifySeed(), previous)
    console.log('Synthetic demo seed already installed.', previous)
  } else {
    assert.equal(sql(`SELECT count(*) FROM identity_users WHERE "Email" NOT LIKE '%@demo.banking.test';`), '0',
      'Seed requires a dedicated demo database without existing portal accounts')
    const agents = await setupAccounts()
    const verified = new Set(sql('SELECT "Email" FROM identity_users WHERE "EmailConfirmed";').split(/\r?\n/))
    const publicClient = browser()
    const products = await publicClient.send('/products', 200)
    let sampleFiles
    let expiryId
    let breachId
    let staffRefreshedAt = Date.now()
    for (const [i, name] of customers.entries()) {
      if (Date.now() - staffRefreshedAt >= 7 * 60_000) {
        for (const actor of agents) await actor.post('/auth/refresh', 200)
        staffRefreshedAt = Date.now()
      }
      const owner = await setupCustomer(name, i, verified)
      sampleFiles ??= await fixtures(owner)
      const primary = ['EMPTY', 'EXPIRED', 'WITHDRAWN', 'APPROVED', 'REJECTED', 'INFO_REQUESTED', 'UNDER_REVIEW'][i] ?? 'SUBMITTED'
      const app = await application(owner, agents[3 + i % 2], products, sampleFiles, 'CREDIT_CARD', primary, name)
      if (primary === 'EXPIRED') expiryId = app.id
      if (i < 15) {
        const product = ['SAVINGS_ACCOUNT', 'FIXED_DEPOSIT', 'PERSONAL_LOAN'][Math.floor(i / 5)]
        await application(owner, agents[3 + i % 2], products, sampleFiles, product,
          i === 0 ? 'BLOCKED' : i < 3 || i >= 10 ? 'DRAFT' : 'SUBMITTED', `${name}:secondary`, i < 3)
      }
      const sample = i === 0 ? (await owner.send('/tickets/assistant-samples', 200)).find((item) => item.category === 'PRODUCT_QUERY') : undefined
      const category = sample?.category ?? categories[i % categories.length]
      const id = await ticket(owner, agents[category === 'FRAUD_SECURITY' ? 2 : i % 2], category, i,
        category === 'APPLICATION_STATUS' ? app.id : undefined, sample)
      if (sample) breachId = id
      if (i < 10) {
        const second = categories[(i + 3) % categories.length]
        await ticket(owner, agents[second === 'FRAUD_SECURITY' ? 2 : i % 2], second, i + 20)
      }
      console.log(`Seeded synthetic customer scenario ${i + 1}/20.`)
    }
    for (const id of [expiryId, breachId]) assert.match(id, /^[0-9a-f-]{36}$/)
    sql(`UPDATE applications SET "ExpiresAt" = now() - interval '1 minute' WHERE "Id" = '${expiryId}' AND "Status" = 'DRAFT';
      UPDATE ticket_sla_cycles SET "FirstResponseDueAt" = now() - interval '1 minute'
      WHERE "TicketId" = '${breachId}' AND "FirstRespondedAt" IS NULL AND "FirstBreachedAt" IS NULL;`)
    compose(['restart', 'api'])
    await until(() => sql(`SELECT "Status" FROM applications WHERE "Id" = '${expiryId}';`) === 'EXPIRED',
      'The application worker did not expire the demo draft')
    await until(() => sql(`SELECT "FirstBreachedAt" IS NOT NULL FROM ticket_sla_cycles WHERE "TicketId" = '${breachId}';`) === 't',
      'The support worker did not record the demo SLA breach')
    const counts = verifySeed()
    await writeFile(donePath, JSON.stringify(counts, null, 2) + '\n', { mode: 0o600 })
    console.log(counts)
    console.log('Synthetic demo seed installed. Demo logins and authenticators are saved locally under', directory)
  }
} finally {
  await lock.close()
  await unlink(lockPath)
}
