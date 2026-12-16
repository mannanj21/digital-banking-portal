import assert from 'node:assert/strict'
import { createHmac } from 'node:crypto'
import { setTimeout as pause } from 'node:timers/promises'

export function totp(secret, offset = 0) {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'
  const bits = [...secret].map((character) => alphabet.indexOf(character).toString(2).padStart(5, '0')).join('')
  const key = Buffer.from((bits.match(/.{8}/g) ?? []).map((byte) => Number.parseInt(byte, 2)))
  const counter = Buffer.alloc(8)
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30_000) + offset))
  const digest = createHmac('sha1', key).update(counter).digest()
  const position = digest[digest.length - 1] & 15
  return String((digest.readUInt32BE(position) & 0x7fffffff) % 1_000_000).padStart(6, '0')
}

export class Client {
  constructor(origin, cookies = new Map(), { retryLimited = false } = {}) {
    this.origin = origin
    this.cookies = new Map(cookies)
    this.retryLimited = retryLimited
  }

  async send(path, expected, { method = 'GET', body, csrf, retryLimited = this.retryLimited } = {}) {
    const headers = { Accept: 'application/json', Cookie: [...this.cookies].map(([key, value]) => `${key}=${value}`).join('; ') }
    if (csrf) headers['X-CSRF-Token'] = csrf
    if (body !== undefined) headers['Content-Type'] = 'application/json'
    const response = await fetch(`${this.origin}/api/v1${path}`, {
      method, headers, body: body === undefined ? undefined : JSON.stringify(body), signal: AbortSignal.timeout(12_000),
    })
    for (const cookie of response.headers.getSetCookie()) {
      assert.match(cookie, /; secure/i)
      assert.match(cookie, /; httponly/i)
      assert.match(cookie, /; samesite=strict/i)
      assert.match(cookie, /; path=\//i)
      const [key, value] = cookie.split(';', 1)[0].split('=')
      if (value) this.cookies.set(key, value)
      else this.cookies.delete(key)
    }
    const statuses = Array.isArray(expected) ? expected : [expected]
    if (retryLimited && response.status === 429 && !statuses.includes(429)) {
      const delay = Number(response.headers.get('retry-after'))
      assert.ok(delay >= 1 && delay <= 60, 'The rate limit provides a bounded Retry-After value')
      await response.arrayBuffer()
      await pause(delay * 1000 + 100)
      return this.send(path, expected, { method, body, csrf, retryLimited: false })
    }
    const data = response.headers.get('content-type')?.includes('json') ? await response.json() : undefined
    assert.ok(statuses.includes(response.status), `${method} ${path} expected ${expected}, received ${response.status} (${data?.code ?? 'no code'})`)
    return data
  }

  async post(path, expected, body, retry = true) {
    return this.mutate('POST', path, expected, body, retry && (this.retryLimited || path === '/auth/login' || path.includes('/documents')))
  }

  async mutate(method, path, expected, body, retryLimited = this.retryLimited) {
    const { token } = await this.send('/auth/csrf', 200)
    return this.send(path, expected, { method, body, csrf: token, retryLimited })
  }
}

export async function waitForMailLink(mailpit, recipient, subject) {
  for (let attempt = 0; attempt < 55; attempt++) {
    const inbox = await fetch(`${mailpit}/api/v1/messages?limit=100`, { signal: AbortSignal.timeout(4_000) })
    assert.equal(inbox.status, 200)
    const { messages } = await inbox.json()
    const match = messages.find((message) => message.Subject === subject && message.To.some((to) => to.Address === recipient))
    if (match) {
      const response = await fetch(`${mailpit}/api/v1/message/${match.ID}`, { signal: AbortSignal.timeout(4_000) })
      assert.equal(response.status, 200)
      const message = await response.json()
      const link = message.Text.match(/https?:\/\/[^\s]+#token=([A-Za-z0-9_-]{43})/)
      assert.ok(link, 'Security mail contains a purpose-bound token in the link fragment')
      return link[1]
    }
    await pause(1_000)
  }
  throw new Error(`Mailpit did not receive the expected ${subject} message`)
}
