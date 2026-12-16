import { useState } from 'react'
import { postIdentity } from '../../api/identity'
import { usePortalResource } from '../../api/usePortalResource'
import { FeedbackState, StatusBadge, statusLabel } from '../../app/ui'
import { useCommand } from '../customers/useCommand'
import { Card, Form, textValue } from '../identity/forms'

type Reply = { templateCode: string; tone: string; text: string; pairedActionId: string | null }
type Action = { id: string; rank: number; rationale: string; parameters: Record<string, string> }
type Flag = { value: boolean; reason: string }
type Analysis = {
  summary: string | null
  sentiment: { label: string; score: number; reason: string; trend: string } | null
  handlingNotes: string[]
  suggestedReplies: Reply[]
  nextActions: Action[]
  flags: Record<string, Flag>
}
type View = {
  status: string
  id: string | null
  model: string
  provider: string
  ticketVersion: number | null
  ruleCodes: string[]
  analysis: Analysis | null
  catalog: { id: string; available: boolean; reason: string }[]
}
type Intent = { intent?: string; draft?: string }

const actionLabels: Record<string, string> = {
  REQUEST_DOC_RESUBMISSION: 'Review document replacement', SEND_STATUS_UPDATE: 'Prepare a status update',
  ESCALATE_TO_REVIEWER: 'Refer to Operations', ESCALATE_TO_SENIOR_AGENT: 'Refer to senior support',
  CHANGE_PRIORITY: 'Update ticket priority', ADD_INTERNAL_NOTE: 'Open an internal note',
  LINK_APPLICATION: 'Choose an application', FLAG_COMPLIANCE_RISK: 'Flag for compliance review', CLOSE_TICKET: 'Close resolved ticket',
}

export function Assistant({ path, rowVersion, active, onDraft, onIntent, onChange }: {
  path: string; rowVersion: number; active: boolean; onDraft: (draft: string) => void
  onIntent: (intent: string) => void; onChange: () => void
}) {
  const command = useCommand()
  const [revision, setRevision] = useState(0)
  const [notice, setNotice] = useState('')
  const [section, setSection] = useState<'overview' | 'replies' | 'actions'>('overview')
  const [result, setResult] = useState<{ version: number; value: View }>()
  const query = usePortalResource<View>(`${path}/analysis`, rowVersion + revision, true, 30_000)
  const view = query?.value ?? (!query?.error && result?.version === rowVersion ? result.value : undefined)
  const analysis = view?.analysis
  const syntheticOnly = view?.ruleCodes.includes('ASSISTANT_SYNTHETIC_ONLY')

  function refresh() {
    setResult(undefined)
    setRevision((value) => value + 1)
  }

  async function prepare(index: number) {
    if (!view?.id) return
    const prepared = await postIdentity<Intent>(`${path}/analysis/drafts/${index}/prepare`,
      { analysisId: view.id, rowVersion }, true)
    if (prepared.draft) onDraft(prepared.draft)
  }

  async function submitAction(action: Action, confirmed: boolean) {
    if (!view?.id) return
    const input = { analysisId: view.id, rowVersion, parameters: action.parameters, confirmed }
    const result = await postIdentity<Intent>(`${path}/actions/${action.id}`, { ...input, commandId: command.id(action.id, input) }, true)
    command.reset()
    if (result.draft) onDraft(result.draft)
    else if (result.intent) onIntent(result.intent)
    else {
      setNotice('Action recorded. Refreshing the ticket.')
      refresh()
      onChange()
    }
  }

  async function feedback(itemType: 'reply' | 'action', itemIndex: number, outcome: string) {
    if (!view?.id) return
    await postIdentity(`/agent/analysis/${view.id}/feedback`, { itemType, itemIndex, outcome }, true)
    setNotice('Feedback recorded.')
  }

  return <Card id="support-assistant" title="Support assistant" className="assistant-panel">
    <div className="assistant-toolbar">
      {view && <StatusBadge value={view.provider === 'Mock' ? 'MOCK' : 'LIVE'}>{view.provider === 'Mock' ?
        'Offline mock' : `${view.provider} · ${view.model}`}</StatusBadge>}
      <button type="button" className="secondary" onClick={() => { refresh(); onChange() }}>Refresh case</button>
      {active && !syntheticOnly && <Form variant={analysis ? 'secondary' : 'primary'} submit={analysis ? 'Analyze again' : 'Analyze ticket'} onSubmit={async () => {
        setNotice('')
        const value = await postIdentity<View>(`${path}/analysis`, undefined, true)
        setResult({ version: rowVersion, value })
        setRevision((current) => current + 1)
        setSection('overview')
      }} />}
    </div>
    {notice && <p className="notice" role="status">{notice}</p>}
    {!query && !view && <p className="muted" role="status">Checking for analysis…</p>}
    {Boolean(query?.error) && !view && <FeedbackState kind="error" title="Analysis status is unavailable."
      action={<button type="button" className="secondary" onClick={refresh}>Try again</button>} />}
    {syntheticOnly && <p className="notice warning">Analysis is available for verified training accounts. Open Conversation to respond manually.</p>}
    {view?.status === 'UNAVAILABLE' && !syntheticOnly && <p className="notice warning" role="status">
      {view.ruleCodes.some(code => code === 'OPENROUTER_QUOTA' || code === 'GROQ_QUOTA') ? `${view.provider} is rate-limited or has reached its free quota. You can continue with manual support.` :
        view.ruleCodes.includes('GROQ_DATA_CONTROLS') ? 'Groq requires Zero Data Retention for ticket analysis. You can continue with manual support.' :
        view.ruleCodes.some(code => code === 'GROQ_KEY_MISSING' || code === 'GROQ_AUTH') ? 'Groq credentials are missing or were rejected.' :
        view.ruleCodes.some(code => code.startsWith('OPENROUTER_ROUTE') || code === 'OPENROUTER_NO_ELIGIBLE_ENDPOINT') ? 'The configured free OpenRouter route could not be verified or reached. You can continue with manual support.' :
        view.ruleCodes.some(code => code === 'OPENROUTER_KEY_MISSING' || code === 'OPENROUTER_AUTH') ? 'OpenRouter credentials are missing or were rejected.' :
        view.ruleCodes.includes('REDACTOR_UNAVAILABLE') ? 'The redaction service is unavailable. Try again shortly.' :
        active ? 'No analysis is available. You can still work on this ticket.' : 'This ticket is inactive.'}
    </p>}
    {view?.status === 'STALE' && <p className="notice warning" role="status">The ticket changed. Analyze again to see the current next steps.</p>}
    {view?.status === 'RUNNING' && <FeedbackState kind="loading" title="Analysis is running."
      action={<button type="button" className="secondary" onClick={refresh}>Check progress</button>} />}
    {view?.status === 'PARTIAL' && <p className="notice warning" role="status">Some suggestions did not pass validation.</p>}
    {view?.status === 'NOT_ANALYZED' && !syntheticOnly && active && <p className="assistant-empty">
      Analyze the conversation to see the case summary, suggested replies and next steps.</p>}
    {analysis && <>
      <div className="assistant-sections" role="group" aria-label="Analysis sections">
        <button type="button" aria-pressed={section === 'overview'} onClick={() => setSection('overview')}>Case brief</button>
        <button type="button" aria-pressed={section === 'replies'} onClick={() => setSection('replies')}>Replies <span>{analysis.suggestedReplies.length}</span></button>
        <button type="button" aria-pressed={section === 'actions'} onClick={() => setSection('actions')}>Actions <span>{analysis.nextActions.length}</span></button>
      </div>
      <div className="assistant-content" hidden={section !== 'overview'}>
        {analysis.summary && <section><h3>Summary</h3><p>{analysis.summary}</p></section>}
        {analysis.sentiment && <section><h3>Sentiment</h3>
          <div className="meta-line"><StatusBadge value={analysis.sentiment.label.toUpperCase()} />
            <small>Score {analysis.sentiment.score} · {statusLabel(analysis.sentiment.trend)} trend</small></div>
          <p>{analysis.sentiment.reason}</p></section>}
        {analysis.handlingNotes.length > 0 && <section><h3>Next step</h3><ul>{analysis.handlingNotes.map((note, index) => <li key={index}>{note}</li>)}</ul></section>}
        {Object.entries(analysis.flags).filter(([, flag]) => flag.value).map(([key, flag]) => <section key={key} className="assistant-flag">
          <h3>{statusLabel(key)} <StatusBadge value={flag.value ? 'ATTENTION' : 'NEUTRAL'}>{flag.value ? 'Yes' : 'No'}</StatusBadge></h3>
          <p>{flag.reason}</p></section>)}
      </div>
      <div className="assistant-content" hidden={section !== 'replies'}>
        <h3>Suggested replies</h3>
        <p className="muted">Review and edit the draft before sending it to the customer.</p>
        {analysis.suggestedReplies.length === 0 ? <FeedbackState
          title={view?.ruleCodes.includes('REPLY_REJECTED') ? 'No usable draft passed the reply checks.' : 'No reply was prepared.'}
          detail="You can write a reply in the conversation." /> :
        <ol className="suggestion-list" key={view?.id}>{analysis.suggestedReplies.map((reply, index) =>
        <li key={`${reply.templateCode}-${index}`}>
          <StatusBadge value="NEUTRAL">{statusLabel(reply.tone)}</StatusBadge>
          <p className="draft-preview ticket-message">{reply.text}</p>
          <Form submit="Edit in reply composer" onSubmit={() => prepare(index)} />
          <Feedback onSubmit={(outcome) => feedback('reply', index, outcome)} />
        </li>)}</ol>}
      </div>
      <div className="assistant-content" hidden={section !== 'actions'}>
        <h3>Suggested actions</h3>
        {analysis.nextActions.length === 0 ? <FeedbackState title={analysis.suggestedReplies.length ? 'A reply is the next step.' : 'No validated action is available.'}
          detail="Use the case brief and suggested reply to continue the conversation." /> :
        <ol className="suggestion-list" key={view?.id}>{analysis.nextActions.map((action, index) =>
        <li key={action.id}><div className="action-heading"><span className="action-rank" aria-label={`Rank ${action.rank}`}>{action.rank}</span>
          <strong>{actionLabels[action.id] ?? statusLabel(action.id)}</strong></div><p>{action.rationale}</p>
          {Object.values(action.parameters).length > 0 && <small>{Object.values(action.parameters).map(statusLabel).join(', ')}</small>}
          <Form variant="secondary" submit={action.id === 'SEND_STATUS_UPDATE' ? 'Prepare draft' : action.id === 'ADD_INTERNAL_NOTE' ? 'Open note' : 'Use suggestion'} onSubmit={(fields) => submitAction(action, fields.has('confirm'))}>
            {!['SEND_STATUS_UPDATE', 'ADD_INTERNAL_NOTE', 'LINK_APPLICATION'].includes(action.id) &&
              <label className="check-field"><input name="confirm" required type="checkbox" />I confirm this action.</label>}
          </Form>
          <Feedback onSubmit={(outcome) => feedback('action', index, outcome)} />
        </li>)}</ol>}
      </div>
    </>}
  </Card>
}

function Feedback({ onSubmit }: { onSubmit: (outcome: string) => Promise<void> }) {
  const [recorded, setRecorded] = useState(false)
  return recorded ? <p className="muted">Feedback recorded.</p> : <details className="feedback-disclosure"><summary>Give feedback</summary>
    <Form variant="secondary" submit="Record feedback" onSubmit={async (fields) => {
    await onSubmit(textValue(fields, 'outcome'))
    setRecorded(true)
  }}>
    <label className="field">Feedback<select name="outcome" defaultValue="" required>
      <option value="">Choose feedback</option><option value="accepted">Accepted</option><option value="edited">Edited</option>
      <option value="rejected">Rejected</option>
    </select></label>
  </Form></details>
}
