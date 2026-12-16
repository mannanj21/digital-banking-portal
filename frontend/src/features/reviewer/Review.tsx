import { useEffect, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { getIdentity, postIdentity } from '../../api/identity'
import { profileFieldLabels, type InformationRequest, type Rejection } from '../../api/reviewModel'
import { usePortalResource } from '../../api/usePortalResource'
import { DataTable, FeedbackState, PageHeader, Pagination, StatusBadge } from '../../app/ui'
import { formatIndiaTime, statusLabel } from '../customers/Applications'
import { documentLabels, type Product, type ProductFormData } from '../customers/Products'
import { useCommand } from '../customers/useCommand'
import { Card, Form, textValue } from '../identity/forms'

type QueueRow = {
  id: string; productName: string; referenceNo: string; status: string; rowVersion: number
  submittedAt: string | null; updatedAt: string; canClaim: boolean
}
type Document = {
  id: string; documentType: string; status: string; originalFilename: string; contentType: string; attemptNo: number
  isCurrent: boolean; rejectionReason: string | null
}
type Profile = {
  fullName: string; email: string; dateOfBirth: string | null; mobile: string | null; addressLine1: string | null; addressLine2: string | null
  city: string | null; state: string | null; pinCode: string | null; maskedPan: string | null; aadhaarLast4: string | null
  employmentType: string | null; annualIncomeInr: string | null
}
type ReviewData = Omit<QueueRow, 'updatedAt' | 'canClaim'> & {
  productId: string; formData: ProductFormData; profile: Profile; incomeReviewRequired: boolean; snapshotRevision: number
  documents: Document[]; informationRequest: InformationRequest | null; rejection: Rejection | null; decisionNote: string | null
  decidedAt: string | null; history: { toStatus: string; createdAt: string; actorRole: string }[]
}
type Options = { applicationRejections: Rejection[]; documentRejections: string[]; profileFields: string[] }

export function ReviewQueue() {
  const [status, setStatus] = useState('')
  const [page, setPage] = useState(1)
  const [revision, setRevision] = useState(0)
  const query = new URLSearchParams({ page: String(page), ...(status ? { status } : {}) })
  const rows = usePortalResource<QueueRow[]>(`/review/applications?${query}`, revision)
  return <section className="catalogue">
    <PageHeader title="Review queue" description="Claim submitted applications and follow your assigned reviews."
      actions={<button type="button" className="secondary" onClick={() => setRevision((value) => value + 1)}>Refresh queue</button>} />
    <div className="list-toolbar"><label className="field review-filter">Application status<select value={status} onChange={(event) => {
      setStatus(event.target.value)
      setPage(1)
    }}>
      <option value="">Active review work</option><option value="SUBMITTED">Submitted</option>
      <option value="UNDER_REVIEW">My reviews</option><option value="INFO_REQUESTED">Information requested</option>
      <option value="APPROVED">My approvals</option><option value="REJECTED">My rejections</option>
    </select></label></div>
    {!rows ? <FeedbackState kind="loading" title="Loading review queue…" /> : rows.error ?
      <FeedbackState kind="error" title="The review queue could not be loaded." action={<button type="button" className="secondary"
        onClick={() => setRevision((value) => value + 1)}>Try again</button>} /> :
      rows.value?.length ? <DataTable label="Review queue" columns={['Product & reference', 'Status', 'Submitted', 'Action']}>
        {rows.value.map((row) => <QueueEntry key={row.id} row={row} />)}
      </DataTable> : <FeedbackState title="No applications match this view." detail="Choose another application status to see more reviews." />}
    <Pagination page={page} hasMore={(rows?.value?.length ?? 0) >= 25} onChange={setPage} />
  </section>
}

function QueueEntry({ row }: { row: QueueRow }) {
  const navigate = useNavigate()
  const command = useCommand()
  return <tr>
    <td data-label="Product & reference"><strong>{row.productName}</strong><small className="reference">{row.referenceNo}</small></td>
    <td data-label="Status"><StatusBadge value={row.status} /></td>
    <td data-label="Submitted">{row.submittedAt ? formatIndiaTime(row.submittedAt) : '—'}</td>
    <td data-label="Action">{row.canClaim ? <Form variant="secondary" submit="Claim application" onSubmit={async () => {
      const input = { rowVersion: row.rowVersion }
      await postIdentity(`/review/applications/${row.id}/claim`, { ...input, commandId: command.id('claim', input) }, true)
      void navigate(`/review/${row.id}`)
    }} /> : <Link to={`/review/${row.id}`}>Open review <span aria-hidden="true">→</span></Link>}</td>
  </tr>
}

export function ReviewDetail() {
  const { id = '' } = useParams()
  const result = usePortalResource<ReviewData>(`/review/applications/${encodeURIComponent(id)}`)
  if (!result) return <FeedbackState kind="loading" title="Loading review…" />
  if (!result.value) return <FeedbackState kind="error" title="Review unavailable" action={<Link to="/review">Back to review queue</Link>} />
  return <ReviewBody key={id} initial={result.value} />
}

function ReviewBody({ initial }: { initial: ReviewData }) {
  const [review, setReview] = useState(initial)
  const [notice, setNotice] = useState('')
  const product = usePortalResource<Product>(`/products/${review.productId}`, 0, false)
  const options = usePortalResource<Options>('/review/options')
  const navigate = useNavigate()
  const command = useCommand()
  const path = `/review/applications/${review.id}`
  const reviewing = review.status === 'UNDER_REVIEW'
  const active = reviewing || review.status === 'INFO_REQUESTED'

  async function update(action: string, fields: object = {}, resource = path) {
    const body = { rowVersion: review.rowVersion, ...fields }
    await postIdentity(`${resource}/${action}`, { ...body, commandId: command.id(`${resource}/${action}`, body) }, true)
    command.reset()
    if (action === 'release') {
      void navigate('/review', { replace: true })
      return
    }
    setReview(await getIdentity<ReviewData>(path))
    const messages: Record<string, string> = {
      verify: 'Document verified.', reject: 'Document rejected.', 'request-info': 'Information request sent.', decision: 'Decision recorded.',
    }
    setNotice(messages[action])
  }

  return <section className="catalogue">
    <p className="back-link"><Link to="/review">Review queue</Link></p>
    <PageHeader title={review.productName} description={<span className="reference">{review.referenceNo}</span>}
      actions={<StatusBadge value={review.status} />} />
    {notice && <p role="status" className="profile-status">{notice}</p>}
    <div className="settings-grid application-grid">
      <div className="application-stack">
        <ReviewProfile key={review.rowVersion} review={review} active={active} path={path} product={product?.value} />
        <Card title="KYC documents">
          {review.documents.length === 0 && <p>No documents are available.</p>}
          {review.documents.map((item) => <ReviewFile key={`${item.id}-${review.rowVersion}`} item={item} active={active} reviewing={reviewing}
            codes={options?.value?.documentRejections ?? []} onDecision={(action, reason) =>
              update(action, { reasonCode: reason }, `/review/documents/${item.id}`)} />)}
        </Card>
      </div>
      <div className="application-stack">
        {reviewing && options?.value && product?.value && <>
          <CorrectionForm product={product.value} options={options.value} onSend={(fields) => update('request-info', fields)} />
          <DecisionForm options={options.value} onSend={(fields) => update('decision', fields)} />
          <details className="disclosure"><summary>Release application</summary>
            <Form variant="secondary" submit="Return to queue" onSubmit={() => update('release')} />
          </details>
        </>}
        {review.informationRequest && <Card title="Waiting for the customer">
          <p>{review.informationRequest.message}</p>
          <ul>{[...review.informationRequest.requestedFields.map((field) => profileFieldLabels[field] ?? field.slice(5)),
            ...review.informationRequest.requestedDocumentTypes.map((type) => documentLabels[type] ?? type)].map((label) => <li key={label}>{label}</li>)}</ul>
        </Card>}
        {review.decidedAt && <Card title="Recorded decision">
          <p>{formatIndiaTime(review.decidedAt)}</p>{review.rejection && <p>{review.rejection.label}</p>}
          {review.decisionNote && <p>Internal note<br />{review.decisionNote}</p>}
        </Card>}
        <Card title="Review history"><ol className="status-timeline">{review.history.map((entry) =>
          <li key={`${entry.createdAt}-${entry.toStatus}`}><strong>{statusLabel(entry.toStatus)}</strong>
            <span>{formatIndiaTime(entry.createdAt)} · {entry.actorRole}</span></li>)}</ol></Card>
      </div>
    </div>
  </section>
}

function ReviewProfile({ review, active, path, product }: { review: ReviewData; active: boolean; path: string; product?: Product }) {
  const [revealed, setRevealed] = useState('')
  useEffect(() => {
    if (!revealed) return
    const timer = window.setTimeout(() => setRevealed(''), 60_000)
    return () => window.clearTimeout(timer)
  }, [revealed])
  const facts: [string, string | null | undefined][] = [
    ['Name', review.profile.fullName], ['Verified email', review.profile.email], ['Date of birth', review.profile.dateOfBirth],
    ['Mobile', review.profile.mobile], ['Address', [review.profile.addressLine1, review.profile.addressLine2,
      review.profile.city, review.profile.state, review.profile.pinCode].filter(Boolean).join(', ')],
    ['PAN', revealed || review.profile.maskedPan], ['Aadhaar last four', review.profile.aadhaarLast4],
    ['Employment', review.profile.employmentType], ['Annual income (INR)', review.profile.annualIncomeInr],
  ]
  return <Card title="Submitted details">
    <p>Profile revision {review.snapshotRevision}</p>
    {review.incomeReviewRequired && <p className="application-outcome">Annual income is below the product review threshold.</p>}
    <dl className="account-details">{facts.filter(([, value]) => value).map(([label, value]) =>
      <div className="detail-pair" key={label}><dt>{label}</dt><dd>{value}</dd></div>)}</dl>
    {active && review.profile.maskedPan && (revealed ? <button type="button" onClick={() => setRevealed('')}>Hide PAN</button> : <>
      <Form submit="Reveal PAN" onSubmit={async () => setRevealed((await postIdentity<{ pan: string }>(`${path}/reveal-pan`, undefined, true)).pan)} />
      <p><Link to="/security" state={{ reviewId: review.id }}>Confirm your identity</Link> before revealing PAN.</p>
    </>)}
    {product && <dl className="account-details review-product-fields">{product.formSchema.fields.map((field) =>
      review.formData[field.name] != null && <div className="detail-pair" key={field.name}>
        <dt>{field.label}</dt><dd>{String(review.formData[field.name])}</dd>
      </div>)}</dl>}
  </Card>
}

function ReviewFile({ item, active, reviewing, codes, onDecision }: {
  item: Document; active: boolean; reviewing: boolean; codes: string[]; onDecision: (action: 'verify' | 'reject', reason?: string) => Promise<void>
}) {
  const [grant, setGrant] = useState<{ url: string; expiresAt: string }>()
  useEffect(() => {
    if (!grant) return
    const timer = window.setTimeout(() => setGrant(undefined), Math.max(0, Date.parse(grant.expiresAt) - Date.now()))
    return () => window.clearTimeout(timer)
  }, [grant])

  return <section className="kyc-slot">
    <div className="record-heading"><h3>{documentLabels[item.documentType] ?? item.documentType}</h3>
      <StatusBadge value={item.status} /></div>
    <p>{item.originalFilename} · Attempt {item.attemptNo}{item.isCurrent ? '' : ' · Previous version'}</p>
    {item.rejectionReason && <p>Reason {statusLabel(item.rejectionReason)}</p>}
    {active && (['CLEAN', 'VERIFIED', 'REJECTED', 'SUPERSEDED'].includes(item.status)) && <>
      <Form variant="secondary" submit="Get secure file link" onSubmit={async () => setGrant(await getIdentity(`/review/documents/${item.id}/view-url`))} />
      {grant && <a href={grant.url} target="_blank" rel="noreferrer">Open authorized file</a>}
    </>}
    {reviewing && item.isCurrent && item.status === 'CLEAN' && <>
      <Form submit="Verify document" onSubmit={() => onDecision('verify')} />
      <details><summary>Reject document</summary>
      <Form variant="danger" submit="Reject document" onSubmit={(fields) => onDecision('reject', textValue(fields, 'reason'))}>
        <label className="field">Document rejection reason<select name="reason" required defaultValue="">
          <option value="">Select a reason</option>{codes.map((code) => <option key={code} value={code}>{statusLabel(code)}</option>)}
        </select></label>
      </Form></details>
    </>}
  </section>
}

function CorrectionForm({ product, options, onSend }: { product: Product; options: Options; onSend: (fields: object) => Promise<void> }) {
  return <Card title="Request corrections">
    <Form submit="Send information request" onSubmit={(fields) => onSend({
      message: textValue(fields, 'message').trim(), requestedFields: fields.getAll('field'), requestedDocumentTypes: fields.getAll('document'),
    })}>
      <label className="field">Message to the customer<textarea name="message" required maxLength={500} rows={3} /></label>
      <details><summary>Product and profile fields</summary><div className="review-checks">
        {product.formSchema.fields.map((field) => <label className="check-field" key={field.name}>
          <input type="checkbox" name="field" value={`form.${field.name}`} />{field.label}</label>)}
        {options.profileFields.map((field) => <label className="check-field" key={field}>
          <input type="checkbox" name="field" value={field} />{profileFieldLabels[field]}</label>)}
      </div></details>
      <details><summary>Replacement documents</summary><div className="review-checks">
        {product.requiredDocuments.map((item) => <label className="check-field" key={item.documentType}>
          <input type="checkbox" name="document" value={item.documentType} />{documentLabels[item.documentType] ?? item.documentType}</label>)}
      </div></details>
    </Form>
  </Card>
}

function DecisionForm({ options, onSend }: { options: Options; onSend: (fields: object) => Promise<void> }) {
  const [decision, setDecision] = useState('')
  return <Card title="Record decision">
    <Form submit="Confirm decision" onSubmit={(fields) => onSend({ decision,
      reasonCode: decision === 'REJECTED' ? textValue(fields, 'reasonCode') : null, note: textValue(fields, 'note').trim() || null,
    })}>
      <label className="field">Decision<select required value={decision} onChange={(event) => setDecision(event.target.value)}>
        <option value="">Choose a decision</option><option value="APPROVED">Approve</option><option value="REJECTED">Reject</option>
      </select></label>
      {decision === 'REJECTED' && <label className="field">Customer-facing reason<select name="reasonCode" required defaultValue="">
        <option value="">Choose an approved reason</option>
        {options.applicationRejections.map((reason) => <option key={reason.code} value={reason.code}>{reason.label}</option>)}
      </select></label>}
      <label className="field">Internal note (optional)<textarea name="note" rows={3} maxLength={500} /></label>
      <label className="check-field"><input type="checkbox" name="confirmed" required />I confirm this decision.</label>
    </Form>
  </Card>
}
