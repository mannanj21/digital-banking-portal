import { useEffect, useRef, useState, type ReactNode } from 'react'
import { Link, Navigate, useLocation, useNavigate } from 'react-router'
import { getIdentity, PortalError, postIdentity, type AuditSummary, type Role, type Session, type StaffSummary } from '../../api/identity'
import { usePortalResource } from '../../api/usePortalResource'
import { Brand, DataTable, FeedbackState, PageHeader, Pagination, PublicLayout, StatusBadge, statusLabel } from '../../app/ui'
import { Card, Field, Form, textValue } from './forms'

const roleLabels: Record<Role, string> = {
  Customer: 'Customer', Admin: 'Administrator', SupportAgent: 'Support agent', OpsReviewer: 'Operations reviewer',
}

type AccountContent = (session: Session, updates: { unread?: number; refresh: () => void }) => ReactNode

const workLinks: Record<Role, { route: string; label: string; icon: string; detail?: string }[]> = {
  Customer: [
    { route: '/dashboard', label: 'Overview', icon: 'overview' },
    { route: '/products', label: 'Products', icon: 'products' },
    { route: '/applications', label: 'My applications', icon: 'file' },
    { route: '/tickets', label: 'Support tickets', icon: 'message' },
    { route: '/profile', label: 'Profile', icon: 'user' },
  ],
  OpsReviewer: [
    { route: '/review', label: 'Review queue', icon: 'file', detail: 'Claim applications and record review decisions.' },
    { route: '/review/escalations', label: 'Escalations', icon: 'flag', detail: 'Review cases escalated by support.' },
  ],
  SupportAgent: [{ route: '/agent', label: 'Support queue', icon: 'message', detail: 'Claim tickets, review their context and reply to customers.' }],
  Admin: [
    { route: '/admin/staff', label: 'Staff', icon: 'user', detail: 'Invite staff and manage their access.' },
    { route: '/admin/audit', label: 'Audit log', icon: 'file', detail: 'Review the recorded security and workflow events.' },
  ],
}

function sectionFor(path: string, route: string) {
  return path === route || (path.startsWith(route + '/') && !(route === '/review' && path === '/review/escalations'))
}

export function Authenticated({ children, role }: { children: AccountContent; role?: Role }) {
  const result = usePortalResource<Session>('/auth/me')
  const location = useLocation()
  if (!result) return <PublicLayout><FeedbackState kind="loading" title="Checking your session…" /></PublicLayout>
  if (result.error instanceof PortalError && result.error.status === 401) {
    return <Navigate to="/login" replace state={{ returnTo: `${location.pathname}${location.search}` }} />
  }
  if (!result.value) return <PublicLayout><FeedbackState kind="error" title="Your session could not be loaded."
    action={<button type="button" className="secondary" onClick={() => window.location.reload()}>Try again</button>} /></PublicLayout>
  if (role && result.value.role !== role) return <Navigate to="/dashboard" replace />
  return <AccountArea session={result.value} content={children} />
}

export function Browse({ children }: { children: ReactNode }) {
  const session = usePortalResource<Session>('/auth/me')?.value
  return session?.role === 'Customer'
    ? <AccountArea session={session} content={() => children} />
    : <PublicLayout>{children}</PublicLayout>
}

export function GuestEntry({ children }: { children: ReactNode }) {
  const session = usePortalResource<Session>('/auth/me')
  if (!session) return <FeedbackState kind="loading" title="Checking your session…" />
  if (session.value) return <Navigate to="/dashboard" replace />
  return children
}

function AccountArea({ session, content }: { session: Session; content: AccountContent }) {
  const { pathname } = useLocation()
  const navigate = useNavigate()
  const [expanded, setExpanded] = useState(false)
  const [revision, setRevision] = useState(0)
  const unread = usePortalResource<{ count: number }>('/notifications/unread-count', revision, true, 30_000)?.value
  const refresh = () => setRevision((value) => value + 1)
  const links = session.role === 'Customer' ? workLinks.Customer
    : [{ route: '/dashboard', label: 'Overview', icon: 'overview' }, ...workLinks[session.role]]
  const personal = [{ route: '/notifications', label: 'Updates', icon: 'bell' }, { route: '/security', label: 'Account security', icon: 'lock' }]
  const context = [...links, ...personal].find((item) => sectionFor(pathname, item.route))?.label ?? 'Workspace'
  const initials = session.fullName.trim().split(/\s+/).slice(0, 2).map((word) => word[0]?.toUpperCase()).join('')
  function menuItem({ route, label, icon }: { route: string; label: string; icon: string }) {
    const selected = sectionFor(pathname, route)
    return <Link key={route} to={route} aria-current={selected ? 'page' : undefined} onClick={() => setExpanded(false)}>
      <span className={`nav-icon icon-${icon}`} aria-hidden="true" />{label}
      {route === '/notifications' && unread && unread.count > 0 && <span className="unread-count" aria-label={`${unread.count} unread`}>{unread.count}</span>}
    </Link>
  }
  return <div className="workspace">
    <a className="skip-link" href="#main-content">Skip to content</a>
    <aside className="sidebar">
      <div className="sidebar-brand"><Brand to="/dashboard" /><button className="menu-toggle secondary" type="button"
        aria-expanded={expanded} aria-controls="workspace-menu" onClick={() => setExpanded(!expanded)}>{expanded ? 'Close menu' : 'Menu'}</button></div>
      <div id="workspace-menu" className={`sidebar-menu${expanded ? ' expanded' : ''}`}>
        <nav aria-label="Account navigation" className="account-nav">
          <div className="nav-group"><span className="nav-label">Workspace</span>{links.map(menuItem)}</div>
          <div className="nav-group"><span className="nav-label">Account</span>{personal.map(menuItem)}</div>
        </nav>
        <div className="sidebar-footer">
          <div className="account-chip"><span className="avatar" aria-hidden="true">{initials}</span>
            <div><strong>{session.fullName}</strong><small>{roleLabels[session.role]}</small></div>
          </div>
          <Form variant="quiet" submit="Sign out" onSubmit={async () => {
            await postIdentity('/auth/logout', undefined, true)
            void navigate('/login', { replace: true })
          }} />
        </div>
      </div>
    </aside>
    <div className="work-area">
      <div className="work-top"><span>{context}</span><span className="demo-indicator">Training environment</span></div>
      <main id="main-content" className="work-content">{content(session, { unread: unread?.count, refresh })}</main>
    </div>
  </div>
}

export function Dashboard({ session }: { session: Session }) {
  return <><PageHeader title={`Welcome, ${session.fullName}`} description={roleLabels[session.role]} />
    <div className="settings-grid"><Card title="Your workspace"><ul className="link-list">
      {workLinks[session.role].filter(({ route }) => route !== '/dashboard').map((item) => <li key={item.route}>
        <Link to={item.route}>{item.label} <span aria-hidden="true">→</span></Link>{item.detail && <p>{item.detail}</p>}
      </li>)}
    </ul></Card>
    <Card title="Account"><dl className="account-details"><dt>Email</dt><dd>{session.email}</dd>
      <dt>Authenticator</dt><dd>{session.mfaEnabled ? 'Enabled' : 'Optional'}</dd></dl>
      <Link to="/security">Manage account security</Link>
    </Card></div>
  </>
}

export function Security({ session }: { session: Session }) {
  const navigate = useNavigate()
  const destination = useLocation().state as { reviewId?: unknown } | null
  const reviewId = destination?.reviewId
  const reviewPath = session.role === 'OpsReviewer' && typeof reviewId === 'string' && /^[0-9a-f-]{36}$/i.test(reviewId)
    ? `/review/${reviewId}` : undefined
  const [verified, setVerified] = useState(session.recentlyVerified)
  const [notice, setNotice] = useState('')
  async function endSession(path: string, fields?: unknown) {
    await postIdentity(path, fields, true)
    void navigate('/login', { replace: true })
  }

  return <><PageHeader title="Account security" description="Manage your sign-in details and active sessions." />
  <div className="settings-grid">
    <Card title="Identity confirmation">
      <p>Confirm your identity to perform sensitive actions. Confirmation lasts 10 minutes.</p>
      <IdentityConfirmation session={session} onConfirmed={async () => {
        setVerified(true)
        setNotice('Identity confirmed.')
      }} />
      {notice && <p className="notice" role="status">{notice}</p>}
      {verified && reviewPath && <p><Link to={reviewPath}>Return to review</Link></p>}
      <Form variant="secondary" submit="Sign out of all sessions" onSubmit={() => endSession('/auth/logout-all')} />
    </Card>
    {verified && <>
      <Card title="Change password">
        <Form submit="Change password" onSubmit={(data) => endSession('/auth/change-password', {
          currentPassword: textValue(data, 'currentPassword'), newPassword: textValue(data, 'newPassword'),
        })}>
          <Field name="currentPassword" label="Current password" type="password" autoComplete="current-password" maxLength={128} />
          <Field name="newPassword" label="New password" type="password" autoComplete="new-password" minLength={12} maxLength={128} />
        </Form>
      </Card>
      <Card title="Change email">
        <Form submit="Send verification link" onSubmit={async (data) => {
          await postIdentity('/auth/change-email', { email: textValue(data, 'email').trim() }, true)
          setNotice('Check the inbox for your new email address and open the verification link.')
        }}><Field name="email" label="New demo email" type="email" maxLength={254} /></Form>
      </Card>
      {session.role === 'Customer' && <Card title="Authenticator">
        {session.mfaEnabled ? <Form submit="Disable authenticator and sign out" onSubmit={() => endSession('/auth/mfa/disable')} /> :
          <Link to="/mfa" state={{ mode: 'mfa_enrollment_required' }}>Set up an authenticator</Link>}
      </Card>}
    </>}
  </div></>
}

function IdentityConfirmation({ session, onConfirmed }: { session: Session; onConfirmed: () => Promise<void> }) {
  return <Form submit="Confirm identity" onSubmit={async (data) => {
    await postIdentity('/auth/step-up', { password: textValue(data, 'password'), code: textValue(data, 'code') || undefined }, true)
    await onConfirmed()
  }}>
    <Field name="password" label="Current password" type="password" autoComplete="current-password" maxLength={128} />
    {session.mfaEnabled && <Field name="code" label="Six-digit authenticator code" autoComplete="one-time-code" inputMode="numeric" minLength={6} maxLength={6} />}
  </Form>
}

const staffStatuses: Record<StaffSummary['status'], string> = {
  ACTIVE: 'Active', INVITED: 'Pending invitation', INVITATION_EXPIRED: 'Invitation expired', DEACTIVATED: 'Deactivated',
}
type StaffChange = { staff: StaffSummary; kind: 'reset-mfa' | 'deactivate' }

function StaffConfirmation({ change, onCancel, onConfirm }: {
  change: StaffChange; onCancel: () => void; onConfirm: () => Promise<void>
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  useEffect(() => { dialog.current?.showModal() }, [])
  const reset = change.kind === 'reset-mfa'
  const invitation = change.staff.status === 'INVITED'
  const title = reset ? 'Reset MFA' : invitation ? 'Cancel invitation' : 'Deactivate account'
  const detail = reset ? 'This signs them out and requires a new authenticator at their next sign-in.' :
    invitation ? 'The invitation link will stop working.' :
      'This signs them out, blocks future sign-ins and returns any assigned reviews or tickets to the queue. Their account history stays available.'
  return <dialog ref={dialog} className="staff-confirmation" aria-labelledby="staff-confirmation-title" onCancel={(event) => {
    event.preventDefault()
    if (!dialog.current?.querySelector('form[aria-busy="true"]')) onCancel()
  }}>
    <h2 id="staff-confirmation-title">{title}</h2>
    <p><strong>{change.staff.fullName}</strong> · {change.staff.email}</p>
    <p>{detail}</p>
    <Form submit={title} variant={reset ? 'primary' : 'danger'} onSubmit={onConfirm}>
      <button className="secondary" type="button" onClick={onCancel}>Cancel</button>
    </Form>
  </dialog>
}

export function StaffAdmin({ session }: { session: Session }) {
  const [revision, setRevision] = useState(0)
  const [page, setPage] = useState(1)
  const [notice, setNotice] = useState('')
  const [role, setRole] = useState<Role>('SupportAgent')
  const [verifiedUntil, setVerifiedUntil] = useState(session.verificationExpiresAt)
  const [selection, setSelection] = useState<StaffChange>()
  const unlocked = Boolean(verifiedUntil)
  const data = usePortalResource<StaffSummary[]>(`/admin/staff?page=${page}`, revision)

  useEffect(() => {
    if (!verifiedUntil) return
    const timer = window.setTimeout(() => {
      setVerifiedUntil(null)
      setSelection(undefined)
      setNotice('Identity confirmation expired. Confirm your identity to make more changes.')
    }, Math.max(0, Date.parse(verifiedUntil) - Date.now()))
    return () => window.clearTimeout(timer)
  }, [verifiedUntil])

  async function change(path: string, message: string, fields?: unknown) {
    try {
      await postIdentity(path, fields, true)
    } catch (error) {
      if (error instanceof PortalError && error.code === 'STEP_UP_REQUIRED') {
        setVerifiedUntil(null)
        setSelection(undefined)
        setNotice('Confirm your identity again to make staff changes.')
      }
      throw error
    }
    setRevision((value) => value + 1)
    setNotice(message)
  }

  return <><PageHeader title="Staff accounts" description="Invite staff, reset authenticators and manage access." />
  {notice && <p className={unlocked ? 'notice' : 'notice warning'} role="status">{notice}</p>}
  {!unlocked && <Card title="Unlock staff actions" className="staff-verification">
    <p>Confirm your identity to invite staff, reset MFA or deactivate accounts. Confirmation lasts 10 minutes.</p>
    <IdentityConfirmation session={session} onConfirmed={async () => {
      const current = await getIdentity<Session>('/auth/me')
      setVerifiedUntil(current.verificationExpiresAt)
      setNotice('Identity confirmed. Staff actions are available.')
    }} />
  </Card>}
  <div className={unlocked ? 'management-grid' : undefined}>
    <section>
      {!data ? <FeedbackState kind="loading" title="Loading staff…" /> : data.error ?
        <FeedbackState kind="error" title="The staff list is unavailable." action={<button type="button" className="secondary"
          onClick={() => setRevision((value) => value + 1)}>Try again</button>} /> : data.value?.length ?
        <DataTable label="Staff accounts" columns={['Staff member', 'Role & team', 'Status', 'Actions']}>
          {data.value.map((user) => <tr key={user.id}>
            <td data-label="Staff member"><strong>{user.fullName}</strong><small>{user.email}</small></td>
            <td data-label="Role & team">{roleLabels[user.role]}<small>{user.team}{user.isLead ? ' · Lead' : ''}</small></td>
            <td data-label="Status"><StatusBadge value={user.status}>{staffStatuses[user.status]}</StatusBadge></td>
            <td data-label="Actions">{user.email === session.email ? <span className="muted">Your account</span> :
              user.isActive || user.status === 'INVITED' ? unlocked ? <div className="staff-actions">
                {user.isActive && <button type="button" className="secondary"
                  onClick={() => setSelection({ staff: user, kind: 'reset-mfa' })}>Reset MFA</button>}
                <button type="button" className="danger" onClick={() => setSelection({ staff: user, kind: 'deactivate' })}>
                  {user.isActive ? 'Deactivate' : 'Cancel invitation'}
                </button>
              </div> : <span className="muted">Locked</span> : <span className="muted">—</span>}</td>
          </tr>)}
        </DataTable> : <FeedbackState title="No staff accounts on this page." />}
      <Pagination page={page} hasMore={(data?.value?.length ?? 0) >= 25} onChange={setPage} />
    </section>
    {unlocked && <Card title="Invite staff">
      <p>Choose the role for this account. The invitation link goes to the email address you enter and expires after 48 hours.</p>
      <Form submit="Send invitation" onSubmit={async (fields) => {
        const email = textValue(fields, 'email').trim()
        await change('/admin/staff', `Invitation queued for ${email}. Check your local email inbox when using the demo.`, {
          fullName: textValue(fields, 'fullName').trim(), email,
          role, team: textValue(fields, 'team').trim(), isLead: fields.has('isLead'),
        })
      }}>
        <Field name="fullName" label="Full name" minLength={2} maxLength={100} />
        <Field name="email" label="Email address ending in .test" type="email" maxLength={254} />
        <Field name="team" label="Team" minLength={2} maxLength={80} />
        <label className="field">Role<select value={role} onChange={(event) => setRole(event.target.value as Role)}>
          <option value="SupportAgent">Support agent</option><option value="OpsReviewer">Operations reviewer</option><option value="Admin">Administrator</option>
        </select></label>
        {role === 'SupportAgent' && <label className="check-field"><input name="isLead" type="checkbox" />Senior support lead</label>}
      </Form>
    </Card>}
  </div>
  {unlocked && selection && <StaffConfirmation change={selection} onCancel={() => setSelection(undefined)} onConfirm={async () => {
    const message = selection.kind === 'reset-mfa' ? 'Staff MFA reset.' :
      selection.staff.status === 'INVITED' ? 'Staff invitation cancelled.' : 'Staff access deactivated.'
    await change(`/admin/staff/${selection.staff.id}/${selection.kind}`, message)
    setSelection(undefined)
  }} />}
  </>
}

const auditTime = new Intl.DateTimeFormat('en-IN', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Asia/Kolkata' })

export function AuditAdmin() {
  const [page, setPage] = useState(1)
  const [revision, setRevision] = useState(0)
  const data = usePortalResource<AuditSummary[]>(`/admin/audit-logs?page=${page}`, revision)
  return <section><PageHeader title="Audit log" description="Review recorded portal and account security events." />
    {!data ? <FeedbackState kind="loading" title="Loading audit events…" /> : data.error ?
      <FeedbackState kind="error" title="Audit events are unavailable." action={<button type="button" className="secondary"
        onClick={() => setRevision((value) => value + 1)}>Try again</button>} /> : data.value?.length ?
      <DataTable label="Audit events" columns={['Event', 'Actor role', 'Date & time', 'Correlation ID']}>
        {data.value.map((entry) => <tr key={entry.id}>
          <td data-label="Event"><strong>{statusLabel(entry.action)}</strong></td>
          <td data-label="Actor role">{roleLabels[entry.actorRole as Role] ?? entry.actorRole}</td>
          <td data-label="Date & time">{auditTime.format(new Date(entry.occurredAt))} IST</td>
          <td data-label="Correlation ID"><code className="correlation">{entry.correlationId}</code></td>
        </tr>)}
      </DataTable> : <FeedbackState title="No audit events on this page." />}
    <Pagination page={page} hasMore={(data?.value?.length ?? 0) >= 25} onChange={setPage} />
  </section>
}
