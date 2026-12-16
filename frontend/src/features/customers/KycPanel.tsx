import { useCallback, useEffect, useState } from 'react'
import { Link } from 'react-router'
import { getIdentity, postIdentity, updateIdentity } from '../../api/identity'
import { usePortalResource } from '../../api/usePortalResource'
import { FeedbackState, StatusBadge, statusLabel } from '../../app/ui'
import { Card, Form, textValue } from '../identity/forms'
import { documentLabels, type Product } from './Products'
import { useCommand } from './useCommand'

type Document = {
  id: string; documentType: string; status: string; originalFilename: string; attemptNo: number; isCurrent: boolean; rejectionReason?: string
}
type Sample = { id: string; fileName: string; contentType: string; url: string; sizeBytes: number; sha256: string; documentTypes: string[] }
type Upload = { document: Document; upload: { url: string; fields: Record<string, string> } }

export function KycPanel({ applicationId, draft, active, required, onChanged, requested = [] }: {
  applicationId: string; draft: boolean; active: boolean; required: Product['requiredDocuments']; onChanged: () => Promise<void>; requested?: string[]
}) {
  const path = `/applications/${applicationId}/documents`
  const [documents, setDocuments] = useState<Document[]>()
  const [error, setError] = useState(false)
  const samples = usePortalResource<Sample[]>('/kyc/samples')
  const refresh = useCallback(async () => {
    setDocuments(await getIdentity<Document[]>(path))
    setError(false)
    await onChanged()
  }, [path, onChanged])

  useEffect(() => {
    let active = true
    void getIdentity<Document[]>(path).then(
      (value) => { if (active) setDocuments(value) },
      () => { if (active) setError(true) },
    )
    return () => { active = false }
  }, [path])

  const scanning = documents?.some((doc) => doc.isCurrent && doc.status === 'SCANNING') ?? false
  useEffect(() => {
    if (!scanning) return
    let active = true
    let requestPending = false
    const poll = window.setInterval(() => {
      if (requestPending) return
      requestPending = true
      void getIdentity<Document[]>(path).then(async (updated) => {
        if (!active) return
        setDocuments(updated)
        setError(false)
        if (!updated.some((doc) => doc.isCurrent && doc.status === 'SCANNING')) await onChanged()
      }).catch(() => { if (active) setError(true) }).finally(() => { requestPending = false })
    }, 3000)
    return () => { active = false; window.clearInterval(poll) }
  }, [scanning, path, onChanged])

  return <Card title="KYC documents" className="kyc-panel">
    {(draft || requested.length > 0) && <p>Choose a practice file for each document. You have three attempts per document.</p>}
    {error && <p className="form-error" role="alert">Document status could not be loaded. Refresh the page to try again.</p>}
    {!documents && !error && <FeedbackState kind="loading" title="Loading documents…" />}
    {documents && required.map((item) => <DocumentSlot key={item.documentType} active={active} applicationId={applicationId} path={path} type={item.documentType} draft={draft || requested.includes(item.documentType)}
      documents={documents.filter((doc) => doc.documentType === item.documentType)}
      samples={samples?.value?.filter((sample) => sample.documentTypes.includes(item.documentType)) ?? []} refresh={refresh} />)}
  </Card>
}

function DocumentSlot({ applicationId, active, path, type, draft, documents, samples, refresh }: {
  applicationId: string; active: boolean; path: string; type: string; draft: boolean; documents: Document[]; samples: Sample[]; refresh: () => Promise<void>
}) {
  const current = documents.find((doc) => doc.isCurrent)
  const attempts = Math.max(0, ...documents.map((doc) => doc.attemptNo))
  const command = useCommand()
  const completion = useCommand()

  async function complete(id: string) {
    await postIdentity(`${path}/${id}/complete`, { commandId: completion.id('complete', { id }) }, true)
    completion.reset()
    await refresh()
  }

  async function upload(data: FormData) {
    const selected = data.get('localSample')
    let sample: Sample | undefined
    let bytes: Blob
    if (selected instanceof File && selected.size > 0) {
      if (selected.size > 5 * 1024 * 1024) throw new Error('Choose a file no larger than 5 MB.')
      const digest = await crypto.subtle.digest('SHA-256', await selected.arrayBuffer())
      const hash = Array.from(new Uint8Array(digest), (byte) => byte.toString(16).padStart(2, '0')).join('').toUpperCase()
      sample = samples.find((item) => item.sha256 === hash)
      bytes = selected
    } else {
      sample = samples.find((item) => item.id === textValue(data, 'sample'))
      if (!sample) throw new Error('Choose a listed practice file.')
      const response = await fetch(sample.url)
      if (!response.ok) throw new Error('The file could not be loaded.')
      bytes = await response.blob()
    }
    if (!sample) throw new Error('Choose one of the practice files listed for this document.')
    const input = { documentType: type, sampleId: sample.id, sizeBytes: bytes.size, contentType: sample.contentType }
    const result = await postIdentity<Upload>(path, { ...input, commandId: command.id('upload', input) }, true)
    const payload = new FormData()
    for (const [key, value] of Object.entries(result.upload.fields)) payload.append(key, value)
    payload.append('file', new Blob([bytes], { type: sample.contentType }), result.document.originalFilename)
    try {
      const response = await fetch(result.upload.url, {
        method: 'POST', body: payload, credentials: 'omit', redirect: 'error', signal: AbortSignal.timeout(15_000),
      })
      if (!response.ok) throw new Error('The direct upload was rejected. Try the file again.')
    } catch {
      await refresh().catch(() => undefined)
      throw new Error('The direct upload could not finish. Try again, or check the existing upload if you already sent the file.')
    }
    command.reset()
    try {
      await complete(result.document.id)
    } catch (reason) {
      await refresh().catch(() => undefined)
      throw reason
    }
  }

  return <section className="kyc-slot" aria-label={documentLabels[type] ?? type}>
    <div className="record-heading"><h3>{documentLabels[type] ?? type}</h3>
      <StatusBadge value={current?.status ?? 'REQUIRED'} />
    </div>
    {current && <p className="document-file">{current.originalFilename}</p>}
    {current?.status === 'BLOCKED' && <p>The document could not be accepted. Choose a replacement if an attempt remains.</p>}
    {current?.status === 'REJECTED' && current.rejectionReason && <p>Reviewer reason {statusLabel(current.rejectionReason)}.</p>}
    {active && attempts >= 3 && (!current || ['BLOCKED', 'REJECTED', 'EXPIRED', 'DELETED'].includes(current.status)) && <div className="notice warning">
      <strong>Upload limit reached</strong><p>Ask support to review the failed document. If a new upload is needed, you can withdraw this application and start a new one after support confirms the issue.</p>
      <Link to={`/tickets/new?application=${applicationId}&topic=Document%20upload%20limit%20reached`}>Contact document support</Link>
    </div>}
    {draft && <small className="muted">{attempts} of 3 attempts used</small>}
    {draft && current?.status === 'UPLOADING' && <Form variant="secondary" submit="Check existing upload" onSubmit={() => complete(current.id)} />}
    {draft && current?.status !== 'SCANNING' && <>
      {attempts < 3 && samples.length > 0 && <Form submit={current ? 'Upload replacement' : 'Upload document'} onSubmit={upload}>
        <label className="field">Choose a practice file<select name="sample" defaultValue={samples[0].id}>
          {samples.map((sample) => <option key={sample.id} value={sample.id}>{sample.fileName}</option>)}
        </select></label>
        <details><summary>Upload a downloaded practice file</summary>
          <label className="field">Downloaded file<input name="localSample" type="file" accept="application/pdf,image/jpeg,image/png" /></label>
          {samples.map(file => <p key={file.id}><a href={file.url} download>Download {file.fileName}</a></p>)}
        </details>
      </Form>}
      {current && <Form variant="danger" submit="Remove document" onSubmit={async () => {
        await updateIdentity(`${path}/${current.id}?commandId=${command.id('remove', current.id)}`, 'DELETE')
        command.reset()
        await refresh()
      }} />}
    </>}
  </section>
}
