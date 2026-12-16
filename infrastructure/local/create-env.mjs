import { randomBytes } from 'node:crypto'
import { appendFileSync, readFileSync, writeFileSync } from 'node:fs'

const settings = [
  'POSTGRES_PASSWORD',
  'BANKING_MIGRATOR_PASSWORD',
  'BANKING_RUNTIME_PASSWORD',
].map((key) => `${key}=${randomBytes(24).toString('hex')}`)
settings.push('BANKING_PORT=8080')
settings.push(`BANKING_SIGNING_KEY=${randomBytes(32).toString('hex')}`)
settings.push('MAILPIT_PORT=8025')
settings.push(`BANKING_PAN_ENCRYPTION_KEY=${randomBytes(32).toString('hex')}`)
settings.push(`BANKING_PAN_HMAC_KEY=${randomBytes(32).toString('hex')}`)
settings.push(`BANKING_STORAGE_ROOT_PASSWORD=${randomBytes(24).toString('hex')}`)
settings.push(`BANKING_STORAGE_ACCESS_KEY=${randomBytes(10).toString('hex')}`)
settings.push(`BANKING_STORAGE_SECRET_KEY=${randomBytes(24).toString('hex')}`)
settings.push(`BANKING_STORAGE_MASTER_KEY=banking-local:${randomBytes(32).toString('base64')}`)
settings.push('BANKING_STORAGE_PORT=9000')
const path = new URL('../../.env', import.meta.url)

try {
  writeFileSync(path, `${settings.join('\n')}\n`, { flag: 'wx', mode: 0o600 })
  console.log('Created .env with unique local credentials and a session signing key.')
} catch (error) {
  if (error.code !== 'EEXIST') throw error
  const current = readFileSync(path, 'utf8')
  const additions = settings.slice(4).filter((line) => !current.split(/\r?\n/).some((entry) =>
    entry.startsWith(`${line.split('=')[0]}=`),
  ))
  if (additions.length > 0) appendFileSync(path, `\n${additions.join('\n')}\n`)
  console.log('Using the existing .env file with its local credentials preserved.')
}
