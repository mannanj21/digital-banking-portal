import { useState } from 'react'
import { Link, useParams } from 'react-router'
import { PortalError } from '../../api/identity'
import { usePortalResource } from '../../api/usePortalResource'
import { FeedbackState, PageHeader } from '../../app/ui'
import { Card, Form, textValue } from '../identity/forms'

type Field = {
  name: string
  label: string
  type: 'select' | 'integer-select' | 'amount' | 'text'
  required: boolean
  options: { value: string; label: string }[] | null
  minimum: number | null
  maximum: number | null
  maxLength: number | null
  requiredWhen: string | null
}

export type Product = {
  id: string
  code: string
  name: string
  description: string
  formSchema: { fields: Field[] }
  eligibility: { minimumAge: number; incomeReviewThresholdInr: number | null }
  requiredDocuments: { documentType: string; isMandatory: boolean }[]
}

const money = new Intl.NumberFormat('en-IN', { style: 'currency', currency: 'INR', maximumFractionDigits: 2, minimumFractionDigits: 0 })
export const documentLabels: Record<string, string> = {
  PAN_CARD: 'PAN card', ADDRESS_PROOF: 'Address proof', PHOTO: 'Photograph',
  INCOME_PROOF: 'Income proof', BANK_STATEMENT: 'Six-month bank statement',
}

function ProductFacts({ product }: { product: Product }) {
  const amount = product.formSchema.fields.find((field) => field.type === 'amount')
  return <dl className="product-facts">
    <div><dt>Minimum age</dt><dd>{product.eligibility.minimumAge} years</dd></div>
    {amount?.minimum != null && amount.maximum != null && <div><dt>Amount</dt>
      <dd>{money.format(amount.minimum)}–{money.format(amount.maximum)}</dd></div>}
    {product.eligibility.incomeReviewThresholdInr !== null && <div><dt>Annual income review threshold</dt>
      <dd>{money.format(product.eligibility.incomeReviewThresholdInr)}</dd></div>}
  </dl>
}

export function ProductCatalogue() {
  const [revision, setRevision] = useState(0)
  const products = usePortalResource<Product[]>('/products', revision, false)
  return <section className="catalogue">
    <PageHeader title="Banking products" description="Compare products and see what you need to apply." />
    {!products ? <FeedbackState kind="loading" title="Loading products…" /> : products.error ?
      <FeedbackState kind="error" title="The catalogue is unavailable." action={<button className="secondary" type="button"
        onClick={() => setRevision((value) => value + 1)}>Try again</button>} /> :
      products.value?.length ? <div className="product-grid">{products.value.map((product) => <article className="product-card" data-product={product.code} key={product.id}>
        <span className="product-symbol" aria-hidden="true">{product.code === 'FIXED_DEPOSIT' ? '◷' : product.code === 'PERSONAL_LOAN' ? '↗' :
          product.code === 'SAVINGS_ACCOUNT' ? '◎' : '▤'}</span>
        <h2><Link to={`/products/${product.id}`}>{product.name}</Link></h2>
        <p>{product.description}</p>
        <ProductFacts product={product} />
        <Link className="panel-footer-link" to={`/products/${product.id}`}>View details<span className="sr-only"> for {product.name}</span> <span aria-hidden="true">→</span></Link>
      </article>)}</div> : <FeedbackState title="No products are currently available." />}
  </section>
}

export function ProductDetails() {
  const { id = '' } = useParams()
  const result = usePortalResource<Product>(`/products/${encodeURIComponent(id)}`, 0, false)
  if (!result) return <FeedbackState kind="loading" title="Loading product…" />
  if (!result.value) return <ProductUnavailable error={result.error} />
  const product = result.value
  return <>
    <p className="back-link"><Link to="/products">All products</Link></p>
    <PageHeader title={product.name} description={product.description}
      actions={<Link className="button" to={`/applications/new?product=${product.id}`}>Open application form <span aria-hidden="true">→</span></Link>} />
    <div className="settings-grid">
      <Card title="Eligibility and terms">
        <ProductFacts product={product} />
        {product.eligibility.incomeReviewThresholdInr !== null && <p>Income below the threshold is flagged for review.</p>}
      </Card>
      <Card title="Required documents">
        <ul className="check-list">{product.requiredDocuments.filter((item) => item.isMandatory).map((item) =>
          <li key={item.documentType}>{documentLabels[item.documentType] ?? item.documentType}</li>)}</ul>
      </Card>
    </div>
  </>
}

export function ProductUnavailable({ error }: { error: unknown }) {
  return <FeedbackState kind="error" title={error instanceof PortalError && error.status === 404 ? 'Product unavailable' : 'Unable to load product'}
    action={<Link to="/products">Browse products</Link>} />
}

export type ProductFormData = Record<string, string | number | null>

export function ProductForm({ product, initial = {}, submit, onSave, onlyFields }: {
  product: Product; initial?: ProductFormData; submit: string; onSave: (data: ProductFormData) => Promise<void>; onlyFields?: string[]
}) {
  const [values, setValues] = useState<Record<string, string>>(() => Object.fromEntries(
    Object.entries(initial).map(([name, value]) => [name, value === null ? '' : String(value)]),
  ))
  const fields = product.formSchema.fields.filter((field) => onlyFields ? onlyFields.includes(field.name) :
    !field.requiredWhen || values[field.requiredWhen]?.trim())
  function change(name: string, value: string) {
    setValues((current) => ({ ...current, [name]: value }))
  }

  return <Form submit={submit} onSubmit={async (data) => {
    const formData: ProductFormData = {}
    for (const field of fields) {
      const value = textValue(data, field.name).trim()
      if (value !== '') formData[field.name] = field.type === 'amount' || field.type === 'integer-select' ? Number(value) : value
      else if (onlyFields) formData[field.name] = null
    }
    await onSave(formData)
  }}>
    {fields.map((field) => <SchemaField key={field.name} field={field} value={values[field.name] ?? ''}
      required={field.required || (field.requiredWhen !== null && Boolean(values[field.requiredWhen]?.trim()))}
      onChange={(value) => change(field.name, value)} />)}
  </Form>
}

function SchemaField({ field, value, required, onChange }: { field: Field; value: string; required: boolean; onChange: (value: string) => void }) {
  return <label className="field">{field.label}{required ? '' : ' (optional)'}
    {field.options ? <select name={field.name} value={value} onChange={(event) => onChange(event.target.value)}>
      <option value="">Select an option</option>
      {field.options.map((option) => <option key={option.value} value={option.value}>{option.label}</option>)}
    </select> : <input name={field.name} type={field.type === 'amount' ? 'number' : 'text'}
      min={field.minimum ?? undefined} max={field.maximum ?? undefined} maxLength={field.maxLength ?? undefined}
      step={field.type === 'amount' ? '0.01' : undefined} value={value} onChange={(event) => onChange(event.target.value)} />}
    {field.minimum !== null && field.maximum !== null && <small>{money.format(field.minimum)} to {money.format(field.maximum)}</small>}
  </label>
}
