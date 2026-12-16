import { useId, type ReactNode } from 'react'
import { Link, Outlet } from 'react-router'

export function Brand({ to = '/' }: { to?: string }) {
  return <Link to={to} className="brand"><span className="brand-mark" aria-hidden="true"><i /><i /><i /></span>
    <span>Digital Banking<small>Portal</small></span>
  </Link>
}

export function PublicLayout({ access = false, children }: { access?: boolean; children?: ReactNode }) {
  return <div className={access ? 'public-shell access-shell' : 'public-shell'}>
    <a className="skip-link" href="#main-content">Skip to content</a>
    <header className="public-header">
      <Brand />
      <nav aria-label="Portal navigation"><Link to="/products">Products</Link><Link to="/login" className="button secondary">Sign in</Link></nav>
    </header>
    <main id="main-content" className={access ? 'access-main' : 'public-main'}>{access ?
      <><div className="access-visual" aria-hidden="true"><span className="access-arch"><i /><i /><i /></span></div>
        <div className="access-content">{children ?? <Outlet />}</div></> :
      children ?? <Outlet />}</main>
    <footer className="public-footer">Training environment · Use test details only</footer>
  </div>
}

export function PageHeader({ title, description, actions }: { title: string; description?: ReactNode; actions?: ReactNode }) {
  return <header className="page-heading">
    <div><h1>{title}</h1>{description && <p>{description}</p>}</div>
    {actions && <div className="page-actions">{actions}</div>}
  </header>
}

const labels: Record<string, string> = {
  INFO_REQUESTED: 'Information requested', SCANNING: 'Scanning', CLEAN: 'Scan passed',
  FRAUD_SECURITY: 'Fraud & security', PROFILE_ACCOUNT: 'Profile & account',
  KYC_DOCUMENTS: 'KYC documents', PAN_CARD: 'PAN card', ADD_INTERNAL_NOTE: 'Add internal note',
  REQUEST_DOC_RESUBMISSION: 'Request document resubmission',
}

export function statusLabel(value: string) {
  return labels[value] ?? value.toLowerCase().replaceAll('_', ' ').replace(/^./, (first) => first.toUpperCase())
}

export function StatusBadge({ value, children }: { value: string; children?: ReactNode }) {
  return <span className="status-badge" data-state={value}>{children ?? statusLabel(value)}</span>
}

export function FeedbackState({ kind = 'empty', title, detail, action }: {
  kind?: 'loading' | 'error' | 'empty'; title: string; detail?: string; action?: ReactNode
}) {
  return <div className={`feedback-state ${kind}`} role={kind === 'error' ? 'alert' : 'status'}>
    {kind === 'loading' && <span className="spinner" aria-hidden="true" />}
    <strong>{title}</strong>{detail && <p>{detail}</p>}{action}
  </div>
}

export function DataTable({ columns, children, label, sort }: { columns: string[]; children: ReactNode; label: string; sort?: { keys: string[]; active: string; descending: boolean; change: (key: string) => void } }) {
  const id = useId()
  return <div className="table-frame"><table className="data-table" aria-labelledby={id}>
    <caption id={id} className="sr-only">{label}</caption>
    <thead><tr>{columns.map((column, i) => {
      const key = sort?.keys[i]
      const selected = key && key === sort?.active
      return <th scope="col" key={column} aria-sort={selected ? (sort?.descending ? 'descending' : 'ascending') : undefined}>
        {key && sort ? <button type="button" className="sort-heading" onClick={() => sort.change(key)}>{column} <span aria-hidden="true">{selected ? sort.descending ? '↓' : '↑' : '↕'}</span></button> : column}
      </th>
    })}</tr></thead>
    <tbody>{children}</tbody>
  </table></div>
}

export function Pagination({ page, hasMore, onChange }: { page: number; hasMore: boolean; onChange: (page: number) => void }) {
  if (page === 1 && !hasMore) return null
  return <nav className="pager" aria-label="List pages">
    <button className="secondary" type="button" disabled={page === 1} onClick={() => onChange(page - 1)}>Previous</button>
    <span>Page {page}</span>
    <button className="secondary" type="button" disabled={!hasMore} onClick={() => onChange(page + 1)}>Next</button>
  </nav>
}
