import assert from 'node:assert/strict'

const origin = process.argv[2] ?? 'http://localhost:8080'
const unavailable = process.argv.includes('--expect-unavailable')
assert.match(origin, /^https?:\/\//)

async function request(path) {
  return fetch(new URL(path, origin), { signal: AbortSignal.timeout(8_000) })
}

const live = await request('/api/v1/health/live')
assert.equal(live.status, 200)
assert.deepEqual(await live.json(), { status: 'healthy' })

const ready = await request('/api/v1/health')
assert.equal(ready.status, unavailable ? 503 : 200)
assert.deepEqual(await ready.json(), { status: unavailable ? 'unavailable' : 'healthy' })
assert.match(ready.headers.get('cache-control'), /no-store/)

const home = await request('/')
assert.equal(home.status, 200)
const contentPolicy = (home.headers.get('content-security-policy') ?? '').split(';').map((directive) => directive.trim())
for (const directive of ["default-src 'self'", "base-uri 'none'", "object-src 'none'", "frame-ancestors 'none'", "form-action 'self'"]) {
  assert.ok(contentPolicy.includes(directive), `Missing browser policy: ${directive}`)
}
assert.doesNotMatch(contentPolicy.join(';'), /'unsafe-(?:inline|eval)'/)
assert.equal(home.headers.get('x-content-type-options'), 'nosniff')
assert.equal(home.headers.get('referrer-policy'), 'no-referrer')
if (new URL(origin).hostname === 'localhost') assert.equal(home.headers.get('server'), null)
const html = await home.text()
assert.match(html, /<title>Digital Banking Portal<\/title>/)
const asset = html.match(/<script[^>]* src="([^"]+)"/)
assert.ok(asset, 'The portal must link a built frontend bundle')
const bundle = await request(asset[1])
assert.equal(bundle.status, 200)
assert.match(await bundle.text(), /\/api\/v1\/health/)

const missing = await request('/api/v1/unrecognized')
assert.equal(missing.status, 404)
assert.match(missing.headers.get('content-type'), /application\/problem\+json/)
const problem = await missing.json()
assert.equal(problem.code, 'HTTP_404')
assert.equal(problem.correlationId, missing.headers.get('x-correlation-id'))

console.log(`Portal smoke checks passed with database ${unavailable ? 'unavailable' : 'ready'}.`)
