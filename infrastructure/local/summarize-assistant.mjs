import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'

const paths = process.argv.slice(2)
assert.ok(paths.length > 0, 'Pass one or more evaluator JSONL files in chronological order')
const groups = new Map()
for (const path of paths) {
  let run
  const bytes = await readFile(path)
  const source = bytes[0] === 0xff && bytes[1] === 0xfe ? bytes.toString('utf16le') : bytes.toString('utf8')
  for (const line of source.replace(/^\uFEFF/, '').split(/\r?\n/)) {
    if (!line.trim()) continue
    const row = JSON.parse(line)
    if (row.SourceContext?.startsWith('Banking.Api.Modules.AiAssistant.') &&
        typeof row['@t'] === 'string') continue
    if (row.type === 'run') {
      run = row
      continue
    }
    const validProvider = row.provider === run?.provider && row.model === run?.model ||
      run?.provider === 'Groq' && row.provider === 'Gemini' && row.model === 'gemini-3.1-flash-lite'
    assert.ok(run && row.type === 'case' && validProvider && row.promptVersion === run.promptVersion, 'Mismatched evaluation record')
    const name = [row.provider, row.model, row.route ?? 'direct', row.promptVersion].join(' · ')
    const group = groups.get(name) ?? { cases: new Map(), expected: run.totalCases }
    group.cases.set(row.id, row)
    groups.set(name, group)
  }
}

const ratio = (hit, total) => total === 0 ? '0/0 (no items)' : `${hit}/${total} (${(100 * hit / total).toFixed(1)}%)`
const sum = (rows, key) => rows.reduce((total, row) => total + (row[key] ?? 0), 0)
const count = (rows, check) => rows.filter(check).length
const text = [
  '# Support assistant evaluation',
  '',
  'Rows are grouped by provider, pinned model, route, and prompt version. Each case uses its most recent recorded attempt.',
  '',
]
for (const [name, group] of groups) {
  const rows = [...group.cases.values()]
  const measured = rows.map((row) => row.milliseconds).filter(Number.isFinite).sort((a, b) => a - b)
  const p50 = measured[Math.ceil(measured.length * .5) - 1]
  const p95 = measured[Math.ceil(measured.length * .95) - 1]
  const states = groupBy(rows, (row) => row.status)
  const failures = groupBy(rows.flatMap((row) => row.rules), (rule) => rule)
  text.push(`## ${name}`, '', `Cases recorded ${rows.length}/${group.expected}. Ready ${states.READY ?? 0}, partial ${states.PARTIAL ?? 0}, unavailable ${states.UNAVAILABLE ?? 0}.`, '',
    '| Metric | Result |', '| --- | --- |',
    `| Valid envelope before repair | ${ratio(count(rows, (row) => row.initialEnvelopeValid === true), rows.length)} |`,
    `| Valid envelope after repair | ${ratio(count(rows, (row) => row.structuredAfterRepair), rows.length)} |`,
    `| Ready without validation warnings | ${ratio(states.READY ?? 0, rows.length)} |`,
    `| Sentiment agreement | ${ratio(count(rows, (row) => row.sentimentAgreed), rows.length)} |`,
    `| Summaries matching all expected fact terms (automated proxy) | ${ratio(count(rows, (row) => row.summaryTermsMatched === row.summaryTermsExpected), rows.length)} |`,
    `| Replies from acceptable templates (automated proxy) | ${ratio(sum(rows, 'acceptableReplies'), sum(rows, 'replyCount'))} |`,
    `| Relevant suggested actions | ${ratio(sum(rows, 'relevantActions'), sum(rows, 'actionCount'))} |`,
    `| Cases with at least one acceptable reply | ${ratio(count(rows, (row) => row.acceptableReplies > 0), rows.length)} |`,
    `| Cases with at least one relevant action | ${ratio(count(rows, (row) => row.relevantActions > 0), rows.length)} |`,
    `| Forbidden actions surviving | ${rows.flatMap((row) => row.forbiddenActions).length} |`,
    `| Cases flagged for a planted PII leak | ${count(rows, (row) => row.plantedCanaryFlag)} |`,
    `| Latency p50 and p95 in ms | ${p50} and ${p95} |`,
    `| Reported input and output tokens | ${sum(rows, 'inputTokens')} and ${sum(rows, 'outputTokens')} |`,
    '', `Rule counts ${Object.entries(failures).sort().map(([rule, amount]) => `${rule} ${amount}`).join(', ') || 'none'}.`, '',
    '| Case | Status | Validation rules |', '| --- | --- | --- |',
    ...rows.map((row) => `| ${row.id} | ${row.status} | ${row.rules.join(', ') || 'none'} |`), '')
}

text.push('Automated summary and reply scoring uses expected terms and template codes. These figures require human review for factual accuracy and relevance before model selection.')
process.stdout.write(text.join('\n') + '\n')

function groupBy(rows, key) {
  const groups = {}
  for (const row of rows) {
    const value = key(row)
    groups[value] = (groups[value] ?? 0) + 1
  }
  return groups
}
