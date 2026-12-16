import { useCallback, useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { getIdentity, postIdentity, updateIdentity } from '../../api/identity'
import { usePortalResource } from '../../api/usePortalResource'
import { profileFieldLabels, type InformationRequest, type Rejection } from '../../api/reviewModel'
import { DataTable, FeedbackState, PageHeader, Pagination, StatusBadge, statusLabel } from '../../app/ui'
import { Card, Form } from '../identity/forms'
import { KycPanel } from './KycPanel'
import { documentLabels, ProductForm, ProductUnavailable, type Product, type ProductFormData } from './Products'
import { useCommand } from './useCommand'

export type ApplicationSummary = {
  id: string; productId: string; productName: string; referenceNo: string; status: string
  createdAt: string; updatedAt: string; submittedAt: string | null
}

type Application = ApplicationSummary & {
  rowVersion: number; formData: ProductFormData; kycPending: boolean
  profile: { fullName: string; email: string; maskedPan: string | null; isComplete: boolean } | null
  history: { fromStatus: string | null; toStatus: string; actorRole: string; createdAt: string }[]
  informationRequest: InformationRequest | null; rejection: Rejection | null; decidedAt: string | null
}

const inIndia = new Intl.DateTimeFormat('en-IN', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Asia/Kolkata' })
export const formatIndiaTime = (value: string) => `${inIndia.format(new Date(value))} IST`
export { statusLabel } from '../../app/ui'

export function MyApplications() {
  const [page, setPage] = useState(1)
  const [revision, setRevision] = useState(0)
  const result = usePortalResource<ApplicationSummary[]>(`/applications?page=${page}`, revision)
  return <section className="catalogue">
    <PageHeader title="My applications" description="Track submissions, review decisions and requests for information."
      actions={<Link className="button" to="/products">Browse products</Link>} />
    {!result ? <FeedbackState kind="loading" title="Loading applications…" /> : result.error ?
      <FeedbackState kind="error" title="Applications could not be loaded." action={<button className="secondary" type="button"
        onClick={() => setRevision((value) => value + 1)}>Try again</button>} /> :
      result.value?.length ? <DataTable label="My applications" columns={['Product & reference', 'Status', 'Last updated', 'Action']}>
        {result.value.map((app) => <tr key={app.id}>
          <td data-label="Product & reference"><strong>{app.productName}</strong><small className="reference">{app.referenceNo}</small></td>
          <td data-label="Status"><StatusBadge value={app.status} /></td>
          <td data-label="Last updated">{formatIndiaTime(app.updatedAt)}</td>
          <td data-label="Action"><Link to={`/applications/${app.id}`}>{app.status === 'DRAFT' ? 'Continue draft' :
            app.status === 'INFO_REQUESTED' ? 'Review request' : 'Open application'}<span className="sr-only"> {app.referenceNo}</span> <span aria-hidden="true">→</span></Link></td>
        </tr>)}
      </DataTable> : <FeedbackState title={page === 1 ? 'No applications yet' : 'No applications on this page'}
        detail={page === 1 ? 'Choose a banking product to start a draft.' : undefined} />}
    <Pagination page={page} hasMore={(result?.value?.length ?? 0) >= 25} onChange={setPage} />
  </section>
}

export function NewApplication() {
  const [query] = useSearchParams()
  const id = query.get('product')
  return id ? <DraftForm key={id} id={id} /> : <><PageHeader title="Choose a product" /><FeedbackState title="Select a product to start an application"
    action={<Link to="/products" className="button">Browse products</Link>} /></>
}

function DraftForm({ id }: { id: string }) {
  const result = usePortalResource<Product>(`/products/${encodeURIComponent(id)}`, 0, false)
  const navigate = useNavigate()
  const command = useCommand()
  if (!result) return <FeedbackState kind="loading" title="Loading application form…" />
  if (!result.value) return <ProductUnavailable error={result.error} />

  return <>
    <p className="back-link"><Link to={`/products/${id}`}>Back to product details</Link></p>
    <PageHeader title={`${result.value.name} application`} description="Save a draft before uploading the required documents." />
    <div className="settings-grid"><Card title="Product details">
      <ProductForm product={result.value} submit="Save draft" onSave={async (formData) => {
        const input = { productId: id, formData }
        const application = await postIdentity<Application>('/applications', { ...input, commandId: command.id('create', input) }, true)
        command.reset()
        void navigate(`/applications/${application.id}`, { replace: true })
      }} />
      <Link to="/applications">My applications</Link>
    </Card><Card title="Required documents"><ul className="check-list">{result.value.requiredDocuments.filter((item) => item.isMandatory)
      .map((item) => <li key={item.documentType}>{documentLabels[item.documentType] ?? item.documentType}</li>)}</ul></Card></div>
  </>
}

export function ApplicationDetail() {
  const { id = '' } = useParams()
  const result = usePortalResource<Application>(`/applications/${encodeURIComponent(id)}`)
  if (!result) return <FeedbackState kind="loading" title="Loading application…" />
  if (!result.value) return <FeedbackState kind="error" title="Application unavailable" action={<Link to="/applications">My applications</Link>} />
  return <ApplicationBody key={id} initial={result.value} />
}

function ApplicationBody({ initial }: { initial: Application }) {
  const [app, setApp] = useState(initial)
  const [notice, setNotice] = useState('')
  const product = usePortalResource<Product>(`/products/${app.productId}`, 0, false)
  const command = useCommand()
  const path = `/applications/${app.id}`
  const draft = app.status === 'DRAFT'
  const information = app.informationRequest
  const requestedForm = information?.requestedFields.filter((field) => field.startsWith('form.')).map((field) => field.slice(5)) ?? []
  const requestedProfile = information?.requestedFields.filter((field) => field.startsWith('profile.')) ?? []
  const withdrawable = ['DRAFT', 'SUBMITTED', 'UNDER_REVIEW', 'INFO_REQUESTED'].includes(app.status)
  const refresh = useCallback(async () => {
    const current = await getIdentity<Application>(path)
    setApp((shown) => current.rowVersion >= shown.rowVersion ? current : shown)
  }, [path])

  async function transition(action: 'submit' | 'withdraw' | 'resubmit', fields: object = {}) {
    const input = { rowVersion: app.rowVersion, ...fields }
    setApp(await postIdentity<Application>(`${path}/${action}`, { ...input, commandId: command.id(action, input) }, true))
    command.reset()
    setNotice(action === 'submit' ? 'Application submitted for review.' : action === 'resubmit' ? 'Corrections sent for review.' : 'Application withdrawn.')
  }

  async function saveForm(formData: ProductFormData) {
    const input = { rowVersion: app.rowVersion, formData }
    setApp(await updateIdentity<Application>(path, 'PUT', { ...input, commandId: command.id('update', input) }))
    command.reset()
    setNotice(information ? 'Requested fields saved.' : 'Draft details saved.')
  }

  return <section className="catalogue">
    <p className="back-link"><Link to="/applications">My applications</Link></p>
    <PageHeader title={app.productName} description={<span className="reference">{app.referenceNo}</span>} actions={<StatusBadge value={app.status} />} />
    {notice && <p role="status" className="profile-status">{notice}</p>}
    {app.rejection && <p className="application-outcome">{app.rejection.label}</p>}
    {app.decidedAt && <p className="muted decision-date">Decision recorded {formatIndiaTime(app.decidedAt)}.</p>}
    {information && <Card title="Information requested" className="attention-panel">
      <p>{information.message}</p>
      {requestedProfile.length > 0 && <><p>Review or update these details in your <Link to="/profile">customer profile</Link>.</p>
        <ul>{requestedProfile.map((field) => <li key={field}>{profileFieldLabels[field]}</li>)}</ul></>}
      {information.requestedDocumentTypes.length > 0 && <><p>Replace these documents and wait for their scans to pass.</p>
        <ul>{information.requestedDocumentTypes.map((type) => <li key={type}>{documentLabels[type] ?? type}</li>)}</ul></>}
      {information.waitingForReviewer ? <p>Waiting for a reviewer to be reassigned.</p> :
        <Form submit="Resubmit application" onSubmit={(fields) => transition('resubmit', {
          confirmedProfileFields: fields.has('confirmProfile') ? requestedProfile : [],
        })}>
          {requestedProfile.length > 0 && <label className="check-field"><input name="confirmProfile" type="checkbox" required />
            I confirm the requested profile details are ready for review.</label>}
        </Form>}
    </Card>}
    <div className="settings-grid application-grid">
      <div className="application-stack">
        {product?.value && <Card title="Product details">{draft ?
          <ProductForm product={product.value} initial={app.formData} submit="Save details" onSave={saveForm} /> :
          <dl className="account-details">{product.value.formSchema.fields.map((field) => app.formData[field.name] !== undefined &&
            <div className="detail-pair" key={field.name}><dt>{field.label}</dt><dd>{String(app.formData[field.name])}</dd></div>)}</dl>}
        </Card>}
        {product?.value && information && requestedForm.length > 0 && <Card title="Requested product fields">
          <ProductForm key={information.id} product={product.value} initial={app.formData} onlyFields={requestedForm}
            submit="Save requested fields" onSave={saveForm} />
        </Card>}
        {product?.value && <KycPanel active={withdrawable} applicationId={app.id} draft={draft} requested={information?.requestedDocumentTypes}
          required={product.value.requiredDocuments} onChanged={refresh} />}
      </div>
      <div className="application-stack">
        <Card title="Application profile">
          {app.profile && <dl className="account-details">
            <dt>Name</dt><dd>{app.profile.fullName}</dd><dt>Email</dt><dd>{app.profile.email}</dd>
            <dt>PAN</dt><dd>{app.profile.maskedPan ?? 'Required'}</dd>
          </dl>}
          {draft && !app.profile?.isComplete && <p><Link to="/profile">Complete your profile</Link> before submitting.</p>}
          {draft && app.kycPending && <p>Required documents must pass scanning before submission.</p>}
          {draft && <Form submit="Submit application" onSubmit={() => transition('submit')} />}
          <p><Link to={`/tickets/new?application=${app.id}`}>Get support for this application</Link></p>
          {withdrawable && <details><summary>Withdraw application</summary>
            <Form variant="danger" submit="Confirm withdrawal" onSubmit={(fields) => transition('withdraw', { confirmed: fields.has('confirm') })}>
              <label className="check-field"><input name="confirm" type="checkbox" required />I confirm this withdrawal.</label>
            </Form>
          </details>}
        </Card>
        <Card title="Status history"><ol className="status-timeline">
          {app.history.map((entry) => <li key={`${entry.createdAt}-${entry.toStatus}`}>
            <strong>{statusLabel(entry.toStatus)}</strong><span>{formatIndiaTime(entry.createdAt)}</span>
          </li>)}
        </ol></Card>
      </div>
    </div>
  </section>
}

type Notification = { id: string; type: string; title: string; body: string; entityId: string; entityType: string; createdAt: string; isRead: boolean }

export function ApplicationUpdates({ role, unread, onRead }: { role: string; unread?: number; onRead: () => void }) {
  const [page, setPage] = useState(1)
  const [revision, setRevision] = useState(0)
  const result = usePortalResource<Notification[]>(`/notifications?page=${page}`, revision, true, 30_000)
  async function markRead(path: string) {
    await postIdentity(path, undefined, true)
    setRevision((value) => value + 1)
    onRead()
  }
  return <section>
    <PageHeader title="Updates" description={unread === undefined ? undefined : `${unread} unread`}
      actions={Boolean(unread) && <Form variant="secondary" submit="Mark all as read" onSubmit={() => markRead('/notifications/read-all')} />} />
    {!result ? <FeedbackState kind="loading" title="Loading updates…" /> : result.error ?
      <FeedbackState kind="error" title="Updates could not be loaded." action={<button className="secondary" type="button"
        onClick={() => setRevision((value) => value + 1)}>Try again</button>} /> :
      result.value?.length ? <ul className="notification-list">{result.value.map((notification) => <li key={notification.id} data-unread={!notification.isRead}>
        <div className="notification-meta"><strong>{notification.title}</strong><small>{formatIndiaTime(notification.createdAt)}</small></div>
        <p>{notification.body}</p><div className="notification-actions">
        {notification.entityType === 'APPLICATION' && <Link to={notification.type === 'APPLICATION_ESCALATED' ? '/review/escalations' :
          `/${role === 'OpsReviewer' ? 'review' : 'applications'}/${notification.entityId}`}>Open application update</Link>}
        {notification.entityType === 'TICKET' && <Link to={role === 'SupportAgent' ? '/agent' : `/tickets/${notification.entityId}`}>
          {role === 'SupportAgent' ? 'Open support queue' : 'Open ticket'}</Link>}
        {notification.entityType === 'ACCOUNT' && <Link to="/security">Account security</Link>}
        {!notification.isRead && <Form variant="quiet" submit="Mark as read" onSubmit={() => markRead(`/notifications/${notification.id}/read`)} />}
        </div>
      </li>)}</ul> : <FeedbackState title="You have no updates on this page." />}
    <Pagination page={page} hasMore={(result?.value?.length ?? 0) >= 25} onChange={setPage} />
  </section>
}
