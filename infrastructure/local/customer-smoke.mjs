import assert from 'node:assert/strict'
import { randomBytes, randomInt } from 'node:crypto'
import { Client, waitForMailLink } from './acceptance-client.mjs'

const origin = process.argv[2] ?? 'http://localhost:8080'
const mailpit = process.argv[3] ?? 'http://localhost:8025'
const run = randomBytes(5).toString('hex')
const publicBrowser = new Client(origin)

const products = await publicBrowser.send('/products', 200)
assert.deepEqual(new Set(products.map((product) => product.code)), new Set(['SAVINGS_ACCOUNT', 'FIXED_DEPOSIT', 'CREDIT_CARD', 'PERSONAL_LOAN']))
assert.equal(products.length, 4)
assert.equal((await publicBrowser.send('/products?page=2&pageSize=2', 200)).length, 2)
assert.equal((await publicBrowser.send('/products?page=3&pageSize=2', 200)).length, 0)
const product = (code) => products.find((product) => product.code === code)
const savings = product('SAVINGS_ACCOUNT')
const deposit = product('FIXED_DEPOSIT')
const card = product('CREDIT_CARD')
const loan = product('PERSONAL_LOAN')
assert.deepEqual(await publicBrowser.send(`/products/${savings.id}`, 200), savings)
await publicBrowser.send('/products/00000000-0000-0000-0000-000000000000', 404)
assert.deepEqual(savings.eligibility, { minimumAge: 18, incomeReviewThresholdInr: null })
assert.deepEqual(card.eligibility, { minimumAge: 21, incomeReviewThresholdInr: 300000 })
assert.deepEqual(loan.eligibility, { minimumAge: 21, incomeReviewThresholdInr: 240000 })
assert.equal(savings.formSchema.fields.find((field) => field.name === 'nomineeRelationship').requiredWhen, 'nomineeName')
assert.deepEqual(deposit.formSchema.fields.find((field) => field.name === 'tenureMonths').options.map((option) => option.value), ['6', '12', '24', '36', '48', '60'])
assert.deepEqual(new Set(loan.requiredDocuments.filter((item) => item.isMandatory).map((item) => item.documentType)),
  new Set(['PAN_CARD', 'ADDRESS_PROOF', 'INCOME_PROOF', 'BANK_STATEMENT']))
await publicBrowser.send('/me/profile', 401)
await publicBrowser.post(`/products/${savings.id}/validate-form`, 401, { formData: { variant: 'Premium' } })

async function customer(label) {
  const browser = new Client(origin)
  const email = `${label}-${run}@banking.test`
  const password = `Violet-delta-${randomBytes(16).toString('hex')}`
  await browser.post('/auth/register', 202, { fullName: `Synthetic ${label} Customer`, email, password, consent: true, policyVersion: '1.0' })
  const token = await waitForMailLink(mailpit, email, 'Verify your portal email')
  await browser.post('/auth/verify-email', 204, { token })
  await browser.post('/auth/login', 200, { email, password })
  return { browser, email }
}

const [first, second] = await Promise.all([customer('profile-a'), customer('profile-b')])
const a = first.browser
const b = second.browser
const initial = await a.send('/me/profile', 200)
assert.equal(initial.email, first.email)
assert.equal(initial.isComplete, false)
assert.equal(initial.emailUpdatesEnabled, true)
const options = await a.send('/me/profile/options', 200)
assert.equal(options.states.length, 36)
assert.ok(options.states.includes('Maharashtra'))
assert.deepEqual(options.employmentTypes, ['Salaried', 'Self-employed', 'Student', 'Retired', 'Unemployed', 'Other'])
await a.mutate('PATCH', '/me/notification-preferences', 400, {})
assert.deepEqual(await a.mutate('PATCH', '/me/notification-preferences', 200, { emailUpdatesEnabled: false }), { emailUpdatesEnabled: false })
assert.equal((await a.send('/me/profile', 200)).emailUpdatesEnabled, false)
const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ'
const pan = `ZZZ${alphabet[randomInt(26)]}${alphabet[randomInt(26)]}${String(randomInt(10000)).padStart(4, '0')}Z`
const valid = {
  fullName: '  Fictional Profile Customer  ', dateOfBirth: '1992-04-15', mobile: '+91 90000-00000',
  addressLine1: '100 Fictional Lane', addressLine2: '   ', city: 'Pune', state: 'Maharashtra', pinCode: '411001',
  pan: pan.toLowerCase(), aadhaarLast4: '0123', employmentType: 'Salaried', annualIncomeInr: '300000.25',
}
assert.equal((await a.send('/me/profile', 400, { method: 'PUT', body: valid })).code, 'CSRF_INVALID')
await a.mutate('PUT', '/me/profile', 400, { ...valid, email: second.email })
const invalid = await a.mutate('PUT', '/me/profile', 400, { ...valid, dateOfBirth: '2999-10-15', mobile: '5000000000',
  state: 'Imaginary state', pinCode: '12345', pan: 'WRONG', aadhaarLast4: '000000000000', employmentType: 'Invented', annualIncomeInr: '1.111' })
assert.equal(Object.keys(invalid.errors).length, 8)
const partial = await a.mutate('PUT', '/me/profile', 200, { ...valid, pan: null, employmentType: null, annualIncomeInr: null })
assert.equal(partial.isComplete, false)
assert.equal(partial.emailUpdatesEnabled, false)
const saved = await a.mutate('PUT', '/me/profile', 200, valid)
assert.equal(saved.isComplete, true)
assert.equal(saved.mobile, '+919000000000')
assert.equal(saved.addressLine2, null)
assert.equal(saved.pinCode, '411001')
assert.equal(saved.maskedPan, `******${pan.slice(-4)}`)
assert.equal(saved.aadhaarLast4, '0123')
assert.equal(saved.annualIncomeInr, '300000.25')
assert.equal(saved.fullName, 'Fictional Profile Customer')
assert.equal((await a.send('/auth/me', 200)).fullName, saved.fullName)
assert.ok(!JSON.stringify(saved).toUpperCase().includes(pan))
const edit = await a.mutate('PUT', '/me/profile', 200, { ...valid, pan: null, annualIncomeInr: '9999999999999999.99' })
assert.equal(edit.maskedPan, saved.maskedPan)
assert.equal(edit.annualIncomeInr, '9999999999999999.99')
assert.equal((await b.mutate('PUT', '/me/profile', 409, valid)).code, 'PAN_UNAVAILABLE')
const other = await b.send('/me/profile', 200)
assert.equal(other.email, second.email)
assert.equal(other.maskedPan, null)
assert.equal(other.emailUpdatesEnabled, true)
assert.equal(other.isComplete, false)
console.log('Customer profile ownership, validation, normalization, exact INR, masked PAN, duplicate protection, and independent preferences passed.')

const check = (item, input, status = 200) => a.post(`/products/${item.id}/validate-form`, status, { formData: input })
assert.deepEqual(await check(savings, { variant: 'Premium' }), { valid: true })
await check(savings, { variant: 'Standard', nomineeName: 'Synthetic Nominee' }, 400)
await check(savings, { variant: 'Standard', nomineeName: 'Synthetic Nominee', nomineeRelationship: 'Parent' })
await check(deposit, { amountInr: 10000, tenureMonths: 6 })
await check(deposit, { amountInr: 5000000, tenureMonths: 60 })
await check(deposit, { amountInr: 9999.99, tenureMonths: 6 }, 400)
await check(deposit, { amountInr: 10000, tenureMonths: 18 }, 400)
await check(deposit, { amountInr: '10000', tenureMonths: 6 }, 400)
await check(card, { tier: 'Gold' })
await check(card, { tier: 'Gold', eligibilityApproved: true }, 400)
await check(loan, { amountInr: 50000, tenureMonths: 12, purpose: 'Medical' })
await check(loan, { amountInr: 1000000, tenureMonths: 60, purpose: 'Other' })
await check(loan, { amountInr: 1000000.01, tenureMonths: 60, purpose: 'Other' }, 400)
await check(loan, { amountInr: 50000.001, tenureMonths: 12, purpose: 'Medical' }, 400)
await check(loan, { amountInr: 50000, tenureMonths: 12, purpose: 'Investment' }, 400)
console.log('Seeded product catalogue and authoritative schema checks passed for all four forms.')
