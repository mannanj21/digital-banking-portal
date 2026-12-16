import { spawnSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('../../', import.meta.url))
const project = 'banking-portal-demo-evaluator-guided'
const portal = 'http://localhost:48380'
const inbox = 'http://localhost:48325'
const env = {
  ...process.env,
  COMPOSE_FILE: 'docker-compose.yml',
  COMPOSE_ENV_FILES: '.env',
  BANKING_PORT: '48380',
  MAILPIT_PORT: '48325',
  BANKING_STORAGE_PORT: '48300',
  BANKING_STORAGE_CORS_ORIGIN: portal,
  BANKING_SMTP_HOST: 'mailpit',
  BANKING_SMTP_PORT: '1025',
  BANKING_SMTP_TLS: 'false',
  BANKING_KYC_ACCEPTANCE_SAMPLES: 'true',
  BANKING_ASSISTANT_PROVIDER: 'Mock',
  GEMINI_ENABLED: 'false',
}

function run(command, args) {
  const result = spawnSync(command, args, { cwd: root, env, stdio: 'inherit' })
  if (result.error) throw result.error
  if (result.status !== 0) process.exit(result.status ?? 1)
}

run(process.execPath, ['infrastructure/local/create-env.mjs'])
run('docker', ['compose', '--project-name', project, 'up', '-d', '--build', '--wait', '--wait-timeout', '240'])
run(process.execPath, ['infrastructure/local/seed-demo.mjs', project, portal, inbox])

console.log(`\nPortal ${portal}\nEmail inbox ${inbox}\nLogins .artifacts/demo/${project}/accounts.json`)
