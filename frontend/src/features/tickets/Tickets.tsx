import { useRef, useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { postIdentity, updateIdentity } from '../../api/identity'
import { usePortalResource } from '../../api/usePortalResource'
import { DataTable, FeedbackState, PageHeader, Pagination, StatusBadge } from '../../app/ui'
import { formatIndiaTime, statusLabel } from '../customers/Applications'
import { useCommand } from '../customers/useCommand'
import { Card, Field, Form, textValue } from '../identity/forms'
import { Assistant } from './Assistant'

type TicketRow = { id: string; referenceNo: string; category: string; status: string }
type CustomerRow = TicketRow & { subject: string; updatedAt: string }
type AgentRow = TicketRow & { priority: string; rowVersion: number; canClaim: boolean; escalationLevel: number; sla: Sla }
type Sla = { cycle: number; firstResponseDueAt: string; resolutionDueAt: string; firstRespondedAt: string | null;
  paused: boolean; firstBreached: boolean; resolutionBreached: boolean; firstAtRisk: boolean; resolutionAtRisk: boolean; endedAt: string | null }
type AppChoice = { id: string; referenceNo: string; productName: string; status: string }
type Message = { id: string; sender: string; body: string; isInternalNote: boolean; createdAt: string }
type Ticket = CustomerRow & { rowVersion: number; application: AppChoice | null; messages: Message[] }
type Escalation = { id: string; kind: string; reasonCode: string; createdAt: string; resolvedAt: string | null }
type AgentDetail = { ticket: Ticket; priority: string; escalationLevel: number; sla: Sla; isLead: boolean; escalations: Escalation[];
  linkedApplication: { submissionBlockers: { code: string; label: string }[]; documents: { documentType: string; status: string }[]; informationRequested: boolean;
    requestedDocumentTypes: string[]; application: AppChoice & { rejectionCode: string | null } } | null }
type Options = { categories: string[]; priorities: string[]; reasons: string[] }
type Mutation = { id: string; status: string; rowVersion: number }
type Sample = { category: string; subject: string; message: string }
type TicketSection = 'conversation' | 'assistant' | 'details'

const categories: Record<string, string> = {
  APPLICATION_STATUS: 'Application status', KYC_DOCUMENTS: 'KYC documents', PRODUCT_QUERY: 'Product question',
  PROFILE_ACCOUNT: 'Profile or account', COMPLAINT: 'Complaint', TECHNICAL_ISSUE: 'Technical issue', FRAUD_SECURITY: 'Fraud or security',
}
const active = (status: string) => ['OPEN', 'IN_PROGRESS', 'WAITING_ON_CUSTOMER'].includes(status)

export function Tickets({ agent = false }: { agent?: boolean }) {
  const [page, setPage] = useState(1)
  const [status, setStatus] = useState('')
  const [order, setOrder] = useState({ key: '', descending: false })
  function sortBy(key: string) {
    setOrder({ key, descending: key === order.key ? !order.descending : key === 'priority' })
    setPage(1)
  }
  const [revision, setRevision] = useState(0)
  const route = agent ? '/agent/tickets' : '/tickets'
  const resource = usePortalResource<(CustomerRow | AgentRow)[]>(`${route}?page=${page}${status ? `&status=${status}` : ''}${agent && order.key ? `&sort=${order.key}&descending=${order.descending}` : ''}`, revision)
  const title = agent ? 'Support queue' : 'My support tickets'
  return <section className="catalogue">
    <PageHeader title={title} description={agent ? 'Review priorities, deadlines and tickets assigned to you.' : 'Follow your support conversations and their status.'}
      actions={agent ? <button className="secondary" type="button" onClick={() => setRevision((value) => value + 1)}>Refresh queue</button> :
        <Link className="button" to="/tickets/new">Create a ticket <span aria-hidden="true">↗</span></Link>} />
    {agent && <div className="list-toolbar"><label className="field review-filter">Ticket status<select value={status} onChange={(event) => {
      setStatus(event.target.value)
      setPage(1)
    }}>
      <option value="">Active tickets</option><option value="OPEN">Open</option><option value="IN_PROGRESS">In progress</option>
      <option value="WAITING_ON_CUSTOMER">Waiting on customer</option><option value="RESOLVED">Resolved</option><option value="CLOSED">Closed</option>
    </select></label><label className="field mobile-sort">Sort queue<select value={order.key ? order.key + (order.descending ? '-desc' : '-asc') : ''} onChange={event => {
      const [key, direction] = event.target.value.split('-')
      setOrder({ key, descending: direction === 'desc' }); setPage(1)
    }}><option value="">Default priority order</option>{['reference', 'status', 'priority', 'deadline'].flatMap(key => ['asc', 'desc'].map(dir =>
      <option key={key + dir} value={key + '-' + dir}>{statusLabel(key)} · {dir === 'asc' ? 'Ascending' : 'Descending'}</option>))}</select></label></div>}
    {!resource ? <FeedbackState kind="loading" title="Loading tickets…" /> : resource.error ?
      <FeedbackState kind="error" title="Tickets could not be loaded." action={<button type="button" className="secondary"
        onClick={() => setRevision((value) => value + 1)}>Try again</button>} /> :
      resource.value?.length ? <DataTable label={title} sort={agent ? { keys: ['reference', 'status', 'priority', 'deadline'], active: order.key, descending: order.descending, change: sortBy } : undefined} columns={agent ? ['Ticket & reference', 'Status', 'Priority', 'Service targets', 'Action'] :
        ['Ticket & reference', 'Status', 'Last updated', 'Action']}>{resource.value.map((ticket) =>
        <TicketEntry key={ticket.id} ticket={ticket} route={route} />)}</DataTable> :
        <FeedbackState title={agent ? 'No tickets match this view.' : 'No support tickets on this page.'}
          detail={agent ? 'Choose another ticket status to change the view.' : undefined} />}
    <Pagination page={page} hasMore={(resource?.value?.length ?? 0) === 25} onChange={setPage} />
  </section>
}

function TicketEntry({ ticket, route }: { ticket: CustomerRow | AgentRow; route: string }) {
  const navigate = useNavigate()
  const command = useCommand()
  const category = categories[ticket.category]
  return <tr>
    <td data-label="Ticket & reference"><strong>{'subject' in ticket ? ticket.subject : category}</strong>
      <small className="reference">{ticket.referenceNo}</small>{'subject' in ticket && <small>{category}</small>}</td>
    <td data-label="Status"><StatusBadge value={ticket.status} /></td>
    {'priority' in ticket ? <>
      <td data-label="Priority"><StatusBadge value={ticket.priority} />{ticket.escalationLevel > 0 && <small>Senior queue</small>}</td>
      <td data-label="Service targets"><SlaTimes sla={ticket.sla} /></td>
    </> : <td data-label="Last updated">{formatIndiaTime(ticket.updatedAt)}</td>}
    <td data-label="Action">{'canClaim' in ticket && ticket.canClaim ? <Form variant="secondary" submit="Claim ticket" onSubmit={async () => {
      const input = { rowVersion: ticket.rowVersion }
      await postIdentity(`${route}/${ticket.id}/claim`, { ...input, commandId: command.id('claim', input) }, true)
      void navigate(`${route}/${ticket.id}`)
    }} /> : <Link to={`${route}/${ticket.id}`}>Open ticket <span aria-hidden="true">→</span></Link>}</td>
  </tr>
}

export function NewTicket() {
  const navigate = useNavigate()
  const command = useCommand()
  const [query] = useSearchParams()
  const options = usePortalResource<Options>('/tickets/options')
  const samples = usePortalResource<Sample[]>('/tickets/assistant-samples')
  const [chosen, setChosen] = useState(query.get('topic') ?? '')
  const sample = samples?.value?.find((entry) => entry.subject === chosen)
  const applications = usePortalResource<AppChoice[]>('/applications?pageSize=100')
  return <><p className="back-link"><Link to="/tickets">My support tickets</Link></p>
    <PageHeader title="Create a support ticket" description="Use fictional details only. The support team may use an external AI service on masked ticket text." />
    <Card title="Ticket details" className="form-panel">
    {samples?.value && <label className="field">What do you need help with?<select value={chosen} onChange={(event) => setChosen(event.target.value)}>
      <option value="">Describe another issue</option>
      {samples.value.map((entry) => <option key={entry.subject} value={entry.subject}>{entry.subject}</option>)}
    </select></label>}
    {options?.error || applications?.error ? <FeedbackState kind="error" title="The ticket form could not be loaded." /> : options?.value && applications?.value ?
      <Form key={sample?.subject ?? ''} submit="Send to support" onSubmit={async (fields) => {
        const input = { subject: textValue(fields, 'subject').trim(), category: textValue(fields, 'category'),
          message: textValue(fields, 'message').trim(), applicationId: textValue(fields, 'application') || null }
        const result = await postIdentity<Mutation>('/tickets', { ...input, commandId: command.id('create', input) }, true)
        void navigate(`/tickets/${result.id}`)
      }}>
        <Field name="subject" label="Subject" minLength={3} maxLength={140} defaultValue={sample?.subject} />
        <label className="field">Category<select name="category" required defaultValue={sample?.category ?? ''}>
          <option value="">Choose a category</option>{options.value.categories.map((category) =>
            <option key={category} value={category}>{categories[category]}</option>)}
        </select></label>
        <ApplicationSelect applications={applications.value} selected={query.get('application') ?? ''} />
        <MessageField label="How can we help?" name="message" minLength={3} defaultValue={sample?.message} />
      </Form> : <FeedbackState kind="loading" title="Loading form…" />}
  </Card></>
}

export function TicketDetail({ agent = false }: { agent?: boolean }) {
  const { id = '' } = useParams()
  return <TicketWorkspace key={`${agent}:${id}`} id={id} agent={agent} />
}

function TicketWorkspace({ id, agent }: { id: string; agent: boolean }) {
  const [page, setPage] = useState(1)
  const [revision, setRevision] = useState(0)
  const [notice, setNotice] = useState('')
  const [section, setSection] = useState<TicketSection>('conversation')
  const [actionsOpen, setActionsOpen] = useState(false)
  const [draft, setDraft] = useState<{ text: string; revision: number }>()
  const actionToggle = useRef<HTMLButtonElement>(null)
  const navigate = useNavigate()
  const command = useCommand()
  const route = agent ? '/agent/tickets' : '/tickets'
  const path = `${route}/${id}`
  const data = usePortalResource<Ticket | AgentDetail>(`${path}?messagePage=${page}`, revision, true, agent ? 30_000 : undefined)
  const assigned = data?.value && 'ticket' in data.value ? data.value : undefined
  const ticket = assigned?.ticket ?? (data?.value && !('ticket' in data.value) ? data.value : undefined)

  async function submit(action: string, fields: object = {}, patch = false, redirect = false) {
    if (!ticket) return
    const input = { rowVersion: ticket.rowVersion, ...fields }
    const body = { ...input, commandId: command.id(action, input) }
    if (patch) await updateIdentity<Mutation>(path, 'PATCH', body)
    else await postIdentity<Mutation>(`${path}/${action}`, body, true)
    command.reset()
    if (actionsOpen) {
      setActionsOpen(false)
      actionToggle.current?.focus()
    }
    if (action === 'messages') setDraft(undefined)
    if (redirect) {
      void navigate(route, { replace: true })
      return
    }
    setRevision((value) => value + 1)
    setPage(1)
    const updates: Record<string, string> = { close: 'Ticket closed.', reopen: 'Ticket reopened.', resolve: 'Ticket resolved.',
      messages: agent ? 'Reply sent.' : 'Message sent.', notes: 'Internal note saved.' }
    setNotice(updates[action] ?? 'Ticket updated.')
  }

  if (!data) return <FeedbackState kind="loading" title="Loading ticket…" />
  if (!ticket) return <FeedbackState kind="error" title="Ticket unavailable" action={<Link to={route}>Back to tickets</Link>} />
  const sections: { id: TicketSection; label: string }[] = [{ id: 'conversation', label: 'Conversation' }]
  if (assigned) sections.push({ id: 'assistant', label: 'Assistant' }, { id: 'details', label: 'Case details' })
  else if (ticket.application) sections.push({ id: 'details', label: 'Linked application' })

  return <section className="catalogue ticket-detail">
    <p className="back-link"><Link to={route}>{agent ? 'Support queue' : 'My support tickets'}</Link></p>
    <PageHeader title={ticket.subject} description={<><span className="reference">{ticket.referenceNo}</span> · {categories[ticket.category]}</>}
      actions={<><StatusBadge value={ticket.status} />{assigned && <StatusBadge value={assigned.priority}>
        {statusLabel(assigned.priority)} priority</StatusBadge>}</>} />
    {assigned && ticket.application && <div className="ticket-linked">
      <div><small>Linked application</small><strong>{ticket.application.productName} <span className="reference">{ticket.application.referenceNo}</span></strong></div>
      <StatusBadge value={ticket.application.status} />
      <button className="quiet" type="button" onClick={() => { setSection('details'); setActionsOpen(false) }}>View case details</button>
    </div>}
    <div className="ticket-toolbar">
      {sections.length > 1 && <div className="ticket-tabs" role="group" aria-label="Ticket sections">
        {sections.map(({ id, label }) => <button key={id} className="quiet" type="button" aria-pressed={section === id}
          aria-controls={`ticket-section-${id}`} onClick={() => { setSection(id); setActionsOpen(false) }}>{label}</button>)}
      </div>}
      {ticket.status !== 'CLOSED' && <button ref={actionToggle} className="secondary ticket-actions-toggle" type="button"
        aria-expanded={actionsOpen} aria-controls="ticket-actions" onClick={() => setActionsOpen((value) => !value)}>
        Ticket actions
      </button>}
    </div>
    {ticket.status !== 'CLOSED' && <div id="ticket-actions" hidden={!actionsOpen} onKeyDown={(event) => {
      if (event.key === 'Escape') { setActionsOpen(false); actionToggle.current?.focus() }
    }}>
      {actionsOpen && <section aria-label="Ticket actions" className="identity-card ticket-actions">
        <div className="ticket-action-buttons">
          <button type="button" className="secondary" onClick={() => setRevision((value) => value + 1)}>Refresh details</button>
          {ticket.status === 'RESOLVED' && <Form submit="Reopen ticket" onSubmit={() =>
            agent ? submit('reopen', { operation: 'reopen' }, true) : submit('reopen')} />}
          {agent && active(ticket.status) && <Form submit="Resolve ticket" onSubmit={() => submit('resolve', { operation: 'resolve' }, true)} />}
          {agent && active(ticket.status) && <Form variant="secondary" submit="Release to queue" onSubmit={() => submit('release', {}, false, true)} />}
        </div>
        <details className="ticket-close"><summary>Close ticket</summary>
          <p>Closing this ticket ends the conversation and prevents further replies.</p>
          <Form variant="danger" submit="Confirm closure" onSubmit={(fields) => submit('close',
            { ...(agent ? { operation: 'close' } : {}), confirmed: fields.has('confirm') }, agent)}>
            <label className="check-field"><input name="confirm" required type="checkbox" />I confirm closure.</label>
          </Form>
        </details>
      </section>}
    </div>}
    {notice && <p className="notice" role="status">{notice}</p>}
    <div className="ticket-body">
      <div id="ticket-section-conversation" hidden={section !== 'conversation'}>
        <Card id="ticket-conversation" title="Conversation" className="conversation">
          {ticket.messages.length ? <ol className="conversation-list">{ticket.messages.map((message) =>
            <li key={message.id} data-message={message.isInternalNote ? 'internal' : message.sender === 'Customer' ? 'customer' : 'support'}>
              <div className="message-meta"><strong>{message.isInternalNote ? 'Internal note' : message.sender}</strong>
                <small>{formatIndiaTime(message.createdAt)}</small></div><p className="ticket-message">{message.body}</p>
            </li>)}</ol> : <p>No messages on this page.</p>}
          <TicketPager page={page} hasMore={ticket.messages.length === 50} onPage={setPage} older />
          {active(ticket.status) && <div className="conversation-composer"><Form submit={agent ? 'Send reply' : 'Send message'} onSubmit={(fields) =>
            submit('messages', { body: textValue(fields, 'body'), requestInformation: fields.has('request') })}>
            <MessageField key={draft?.revision} label={agent ? 'Reply to customer' : 'Message to support'} defaultValue={draft?.text} />
            {agent && <label className="check-field"><input name="request" type="checkbox" />Ask the customer for information and pause the resolution timer</label>}
          </Form></div>}
          {agent && ticket.status !== 'CLOSED' && <details id="assistant-note"><summary>Add an internal note</summary>
            <Form submit="Save internal note" onSubmit={(fields) => submit('notes', { body: textValue(fields, 'body') })}>
              <MessageField label="Note for support staff" />
            </Form>
          </details>}
        </Card>
      </div>
      {assigned && <div id="ticket-section-assistant" hidden={section !== 'assistant'}>
        <Assistant path={path} rowVersion={ticket.rowVersion} active={active(ticket.status)}
          onDraft={(text) => {
            setSection('conversation')
            setDraft((value) => ({ text, revision: (value?.revision ?? 0) + 1 }))
            setNotice('Draft placed in the reply composer for review.')
            requestAnimationFrame(() => document.getElementById('ticket-message-body')?.focus())
          }}
          onIntent={(intent) => {
            if (intent === 'NOTE_COMPOSER') {
              setSection('conversation')
              setNotice('Internal note composer opened.')
              requestAnimationFrame(() => {
                const note = document.querySelector<HTMLDetailsElement>('#assistant-note')
                if (note) { note.open = true; note.querySelector('textarea')?.focus() }
              })
            }
            if (intent === 'APPLICATION_SELECTOR') {
              setSection('details')
              setNotice('Choose an application in Case details.')
              requestAnimationFrame(() => document.getElementById('ticket-application-selector')?.focus())
            }
          }}
          onChange={() => setRevision((value) => value + 1)} />
      </div>}
      {(assigned || ticket.application) && <div id="ticket-section-details" className="application-stack" hidden={section !== 'details'}>
        {ticket.application && <Card title="Linked application">
          <p>{ticket.application.productName} · <span className="reference">{ticket.application.referenceNo}</span></p>
          <StatusBadge value={ticket.application.status} />
          {!agent && <p><Link to={`/applications/${ticket.application.id}`}>Open application</Link></p>}
          {assigned?.linkedApplication?.application.rejectionCode && <p>Reason {statusLabel(assigned.linkedApplication.application.rejectionCode)}</p>}
          {assigned?.linkedApplication?.informationRequested && <p>Waiting for application corrections</p>}
          {Boolean(assigned?.linkedApplication?.submissionBlockers.length) && <div className="notice warning">
            <strong>Outstanding application steps</strong><ul>{assigned?.linkedApplication?.submissionBlockers.map(item =>
              <li key={item.code}>{item.label}</li>)}</ul>
          </div>}
          {assigned?.linkedApplication?.documents.map((item) => <div className="linked-document" key={item.documentType}>
            <span>{statusLabel(item.documentType)}</span><StatusBadge value={item.status} /></div>)}
        </Card>}
        {assigned && <AgentControls path={path} data={assigned} submit={submit} />}
      </div>}
    </div>
  </section>
}

type Send = (action: string, fields?: object, patch?: boolean, redirect?: boolean) => Promise<void>

function AgentControls({ path, data, submit }: { path: string; data: AgentDetail; submit: Send }) {
  const options = usePortalResource<Options>('/agent/tickets/options')
  return <>
    <Card title="Service targets">
      <div className="meta-line"><StatusBadge value={data.priority}>{statusLabel(data.priority)} priority</StatusBadge>
        <small>{data.escalationLevel > 0 ? 'Senior support · ' : ''}Cycle {data.sla.cycle}</small></div>
      <SlaTimes sla={data.sla} />
      {active(data.ticket.status) && options?.value && <Form variant="secondary" submit="Save priority" onSubmit={(fields) =>
        submit('priority', { operation: 'priority', priority: textValue(fields, 'priority') }, true)}>
        <label className="field">Priority<select name="priority" key={data.priority} defaultValue={data.priority}>
          {options.value.priorities.filter((value) => data.ticket.category !== 'FRAUD_SECURITY' || value === 'URGENT')
            .map((priority) => <option key={priority} value={priority}>{statusLabel(priority)}</option>)}
        </select></label>
      </Form>}
    </Card>
    {active(data.ticket.status) && !data.ticket.application && <LinkApplication path={path} submit={submit} />}
    {(data.escalations.length > 0 || active(data.ticket.status)) && <Card title="Escalations and flags">
      {data.escalations.length > 0 && <ul className="staff-list">{data.escalations.map((item) => <li key={item.id}>
        <strong>{statusLabel(item.kind)} · {statusLabel(item.reasonCode)}</strong>
        <span>{item.resolvedAt ? 'Resolved' : 'Open'} · {formatIndiaTime(item.createdAt)}</span>
        {data.isLead && data.ticket.status !== 'CLOSED' && item.kind !== 'REVIEWER' && !item.resolvedAt &&
          <Form submit="Resolve escalation" onSubmit={(fields) => submit(`escalations/${item.id}/resolve`, { confirmed: fields.has('confirm') })}>
            <label className="check-field"><input name="confirm" required type="checkbox" />I confirm resolution.</label>
          </Form>}
      </li>)}</ul>}
      {active(data.ticket.status) && options?.value && <details><summary>Raise an escalation or flag</summary>
        <Form variant="secondary" submit="Confirm escalation" onSubmit={(fields) => {
        const kind = textValue(fields, 'kind')
        return submit('escalations', { kind, reasonCode: textValue(fields, 'reason'), confirmed: fields.has('confirm') },
          false, kind === 'SENIOR' || kind === 'COMPLIANCE' && !data.isLead)
      }}>
        <label className="field">Route<select name="kind">
          {data.escalationLevel === 0 && <option value="SENIOR">Senior support</option>}
          {data.ticket.application && ['SUBMITTED', 'UNDER_REVIEW'].includes(data.ticket.application.status) &&
            <option value="REVIEWER">Operations review</option>}
          <option value="COMPLIANCE">Compliance flag</option>
        </select></label>
        <label className="field">Reason<select name="reason" required defaultValue="">
          <option value="">Choose a reason</option>{options.value.reasons.map((reason) =>
            <option key={reason} value={reason}>{statusLabel(reason)}</option>)}
        </select></label>
        <label className="check-field"><input name="confirm" required type="checkbox" />I confirm this escalation.</label>
      </Form></details>}
    </Card>}
  </>
}

function LinkApplication({ path, submit }: { path: string; submit: Send }) {
  const [page, setPage] = useState(1)
  const choices = usePortalResource<AppChoice[]>(`${path}/applications?page=${page}`)
  return <Card title="Link an application">
    {choices?.value?.length ? <Form submit="Link application" onSubmit={(fields) => submit('link',
      { operation: 'link', applicationId: textValue(fields, 'application'), confirmed: fields.has('confirm') }, true)}>
      <ApplicationSelect applications={choices.value} required />
      <label className="check-field"><input name="confirm" required type="checkbox" />I confirm this link.</label>
    </Form> : <FeedbackState kind={choices?.error ? 'error' : choices ? 'empty' : 'loading'}
      title={choices?.error ? 'Applications could not be loaded.' : choices ? 'No applications on this page.' : 'Loading applications…'} />}
    <Pagination page={page} hasMore={(choices?.value?.length ?? 0) === 25} onChange={setPage} />
  </Card>
}

function ApplicationSelect({ applications, selected = '', required = false }: { applications: AppChoice[]; selected?: string; required?: boolean }) {
  return <label className="field">{required ? 'Application' : 'Application (optional)'}
    <select id="ticket-application-selector" name="application" required={required} defaultValue={applications.some((item) => item.id === selected) ? selected : ''}>
      <option value="">{required ? 'Select an application' : 'No linked application'}</option>
      {applications.map((item) => <option key={item.id} value={item.id}>{item.productName} · {item.referenceNo}</option>)}
    </select>
  </label>
}

function MessageField({ label, name = 'body', minLength = 1, defaultValue }: {
  label: string; name?: string; minLength?: number; defaultValue?: string
}) {
  return <label className="field">{label}<textarea id={label === 'Reply to customer' ? 'ticket-message-body' : undefined}
    name={name} required minLength={minLength} maxLength={4000} rows={4} defaultValue={defaultValue} /></label>
}

function TicketPager({ page, hasMore, onPage, older = false }: { page: number; hasMore: boolean; onPage: (page: number) => void; older?: boolean }) {
  if (page === 1 && !hasMore) return null
  return <div className="pager">
    <button className="secondary" type="button" disabled={page === 1} onClick={() => onPage(page - 1)}>{older ? 'Newer messages' : 'Previous'}</button>
    <button className="secondary" type="button" disabled={!hasMore} onClick={() => onPage(page + 1)}>{older ? 'Older messages' : 'Next'}</button>
  </div>
}

function SlaTimes({ sla }: { sla: Sla }) {
  return <dl className="account-details sla-times">
    <dt>First response</dt><dd data-urgency={sla.firstBreached ? 'late' : sla.firstAtRisk ? 'risk' : undefined}>{sla.firstBreached ? 'Breached' : sla.firstRespondedAt ? 'Sent' :
      sla.endedAt ? 'Cycle ended' : `${sla.firstAtRisk ? 'At risk · ' : ''}${formatIndiaTime(sla.firstResponseDueAt)}`}</dd>
    <dt>Resolution</dt><dd data-urgency={sla.resolutionBreached ? 'late' : sla.resolutionAtRisk ? 'risk' : undefined}>{sla.resolutionBreached ? 'Breached' : sla.paused ? 'Paused' :
      sla.endedAt ? 'Cycle ended' : `${sla.resolutionAtRisk ? 'At risk · ' : ''}${formatIndiaTime(sla.resolutionDueAt)}`}</dd>
  </dl>
}

type ReviewerEscalation = { id: string; applicationId: string; applicationReference: string; ticketReference: string;
  reasonCode: string; createdAt: string; canResolve: boolean }

export function ReviewerEscalations() {
  const [page, setPage] = useState(1)
  const [revision, setRevision] = useState(0)
  const command = useCommand()
  const rows = usePortalResource<ReviewerEscalation[]>(`/review/escalations?page=${page}`, revision)
  return <section><PageHeader title="Application escalations" description="Follow up on open requests from support." />
    {!rows ? <FeedbackState kind="loading" title="Loading escalations…" /> : rows.error ?
      <FeedbackState kind="error" title="Escalations could not be loaded." action={<button type="button" className="secondary"
        onClick={() => setRevision((value) => value + 1)}>Try again</button>} /> :
      rows.value?.length ? <DataTable label="Application escalations" columns={['Application & ticket', 'Reason', 'Raised', 'Actions']}>
        {rows.value.map((item) => <tr key={item.id}>
        <td data-label="Application & ticket"><strong>{item.applicationReference}</strong><small>Support ticket {item.ticketReference}</small></td>
        <td data-label="Reason">{statusLabel(item.reasonCode)}</td><td data-label="Raised">{formatIndiaTime(item.createdAt)}</td>
        <td data-label="Actions">{item.canResolve ? <><Link to={`/review/${item.applicationId}`}>Open review</Link>
          <Form variant="secondary" submit="Resolve escalation" onSubmit={async (fields) => {
            const input = { confirmed: fields.has('confirm') }
            await postIdentity(`/review/escalations/${item.id}/resolve`,
              { ...input, commandId: command.id(item.id, input) }, true)
            command.reset()
            setRevision((value) => value + 1)
          }}><label className="check-field"><input name="confirm" required type="checkbox" />I confirm resolution.</label></Form></> :
          <Link to="/review">Claim in review queue</Link>}</td>
      </tr>)}</DataTable> : <FeedbackState title="No open escalations on this page." />}
    <Pagination page={page} hasMore={(rows?.value?.length ?? 0) === 25} onChange={setPage} />
  </section>
}
