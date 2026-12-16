import { useState, type FormEvent, type InputHTMLAttributes, type ReactNode } from 'react'
import { Link, useLocation, useNavigate } from 'react-router'
import { postIdentity, type AuthState } from '../../api/identity'

export function Card({ title, children, className = '', level = 2, id }: {
  title: string; children: ReactNode; className?: string; level?: 1 | 2; id?: string
}) {
  const Heading = level === 1 ? 'h1' : 'h2'
  return <section id={id} className={`identity-card ${className}`}><Heading>{title}</Heading>{children}</section>
}

export function Field({ label, type = 'text', required = true, ...input }: InputHTMLAttributes<HTMLInputElement> & { label: string }) {
  return <label className="field">{label}<input type={type} required={required} {...input} /></label>
}

export function Form({ onSubmit, submit, children, variant = 'primary' }: {
  onSubmit: (data: FormData) => Promise<void>; submit: string; children?: ReactNode
  variant?: 'primary' | 'secondary' | 'quiet' | 'danger'
}) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function handle(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setBusy(true)
    setError('')
    try {
      await onSubmit(new FormData(event.currentTarget))
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'The request could not be completed.')
    } finally {
      setBusy(false)
    }
  }

  return <form className={children ? 'identity-form' : 'identity-form compact-form'} aria-busy={busy} onSubmit={(event) => { void handle(event) }}>
    <fieldset disabled={busy}>{children}<button className={variant} type="submit">{busy && <span className="spinner" aria-hidden="true" />}
      {busy ? 'Please wait…' : submit}</button></fieldset>
    {error && <p className="form-error" role="alert">{error}</p>}
  </form>
}

export function textValue(data: FormData, key: string) { return String(data.get(key) ?? '') }

function emailPassword(data: FormData) {
  return { email: textValue(data, 'email').trim(), password: textValue(data, 'password') }
}

export function useAuthDestination() {
  const navigate = useNavigate()
  const returnTo: unknown = (useLocation().state as { returnTo?: string } | null)?.returnTo
  const customerPath = typeof returnTo === 'string' && /^\/(?:profile|notifications|(?:applications|tickets)(?:\/(?:new|[0-9a-f-]{36}))?)(?:\?|$)/i.test(returnTo)
  const reviewerPath = typeof returnTo === 'string' && /^\/(?:notifications|review(?:\/(?:escalations|[0-9a-f-]{36}))?)(?:\?|$)/i.test(returnTo)
  const agentPath = typeof returnTo === 'string' && /^\/(?:notifications|agent(?:\/tickets(?:\/[0-9a-f-]{36})?)?)(?:\?|$)/i.test(returnTo)
  const requested = customerPath || reviewerPath || agentPath ? returnTo : undefined
  return (auth: AuthState) => {
    if (auth.status === 'authenticated') {
      const destinations = {
        Admin: '/admin/staff', OpsReviewer: reviewerPath ? returnTo : '/review',
        Customer: customerPath ? returnTo : '/dashboard', SupportAgent: agentPath ? returnTo : '/agent',
      }
      const destination = auth.role ? destinations[auth.role] : '/dashboard'
      void navigate(destination, { replace: true })
    } else {
      void navigate('/mfa', { replace: true, state: { mode: auth.status, returnTo: requested } })
    }
  }
}

export function Login() {
  const finished = useAuthDestination()
  return <Card title="Sign in" level={1}>
    <p>Enter your email and password.</p>
    <Form submit="Sign in" onSubmit={async (data) => finished(await postIdentity<AuthState>('/auth/login', emailPassword(data)))}>
      <Field label="Email address" name="email" type="email" autoComplete="username" maxLength={254} />
      <Field label="Password" name="password" type="password" autoComplete="current-password" maxLength={128} />
    </Form>
    <nav className="form-links"><Link to="/forgot-password">Forgot password?</Link><Link to="/register">Create an account</Link></nav>
  </Card>
}

export function Register() {
  const [sent, setSent] = useState(false)
  return <Card title="Create an account" level={1}>
    {sent ? <><p className="notice" role="status">Open the verification email, then return here to sign in.</p><Link to="/login">Go to sign in</Link></> : <>
      <p>For this training portal, use a test identity and an email ending in <code>.test</code>.</p>
      <Form submit="Create account" onSubmit={async (data) => {
        await postIdentity('/auth/register', { ...emailPassword(data), fullName: textValue(data, 'fullName').trim(),
          consent: data.has('consent'), policyVersion: '1.0' })
        setSent(true)
      }}>
        <Field label="Full name" name="fullName" autoComplete="off" minLength={2} maxLength={100} />
        <Field label="Email address" name="email" type="email" autoComplete="username" maxLength={254} />
        <Field label="Password (12 characters or more)" name="password" type="password" autoComplete="new-password" minLength={12} maxLength={128} />
        <label className="check-field"><input type="checkbox" name="consent" required />
          I agree to use test details in this training portal (policy version 1.0).
        </label>
        <p className="muted">Support may send masked fictional case details to an external AI provider. Use test information only.</p>
      </Form>
      <Link to="/login">Already registered? Sign in</Link>
    </>}
  </Card>
}

export function ForgotPassword() {
  const [sent, setSent] = useState(false)
  return <Card title="Reset your password" level={1}>
    {sent ? <p className="notice" role="status">If the address belongs to a verified account, we will send a password reset link.</p> :
      <Form submit="Request reset link" onSubmit={async (data) => {
        await postIdentity('/auth/forgot-password', { email: textValue(data, 'email').trim() })
        setSent(true)
      }}><Field label="Email address" name="email" type="email" autoComplete="username" maxLength={254} /></Form>}
    <Link to="/login">Back to sign in</Link>
  </Card>
}

const tokenPages = {
  verify: { title: 'Verify your email', action: 'Verify email', path: '/auth/verify-email', complete: 'Email verified. You can now sign in.' },
  reset: { title: 'Choose a new password', action: 'Reset password', path: '/auth/reset-password', complete: 'Password changed. Sign in with your new password.' },
  invite: { title: 'Accept your staff invitation', action: 'Continue to authenticator setup', path: '/auth/accept-invite', complete: '' },
}

export function EmailLink({ kind }: { kind: keyof typeof tokenPages }) {
  const [token] = useState(() => new URLSearchParams(window.location.hash.slice(1)).get('token'))
  const [done, setDone] = useState(false)
  const finished = useAuthDestination()
  const page = tokenPages[kind]
  return <Card title={page.title} level={1}>
    {!token ? <p className="notice warning">Open the complete link from your email.</p> : done ? <p className="notice" role="status">{page.complete}</p> :
      <Form submit={page.action} onSubmit={async (data) => {
        window.history.replaceState(window.history.state, '', window.location.pathname)
        const result = await postIdentity<AuthState>(page.path, { token, password: textValue(data, 'password') || undefined })
        if (kind === 'invite') finished(result)
        else setDone(true)
      }}>
        {kind !== 'verify' && <Field label="New password (12 characters or more)" name="password" type="password" autoComplete="new-password" minLength={12} maxLength={128} />}
      </Form>}
    <Link to="/login">Back to sign in</Link>
  </Card>
}

export function Mfa() {
  const mode: unknown = (useLocation().state as { mode?: string } | null)?.mode
  const [setup, setSetup] = useState<{ secret: string }>()
  const [recovery, setRecovery] = useState<string[]>()
  const [useRecovery, setUseRecovery] = useState(false)
  const finished = useAuthDestination()

  function verified(auth: AuthState) {
    if (auth.recoveryCodes?.length) setRecovery(auth.recoveryCodes)
    else finished(auth)
  }

  return <Card title={recovery ? 'Save your recovery codes' : 'Authenticator verification'} level={1}>
    {recovery ? <><p>Save these eight single-use codes somewhere private. They are shown once.</p>
      <ul className="recovery-list">{recovery.map((code) => <li key={code}><code>{code}</code></li>)}</ul>
      <Link to="/dashboard" replace>Continue to the portal</Link>
    </> : <>
      {mode !== 'mfa_required' && <>
        {setup ? <><p>Add a time-based entry in your authenticator and enter this setup key.</p><code className="setup-key">{setup.secret}</code></> :
          <Form submit="Show setup key" onSubmit={async () => setSetup(await postIdentity('/auth/mfa/setup'))} />}
      </>}
      {(mode !== 'mfa_enrollment_required' || setup) && <Form submit="Verify" onSubmit={async (data) => verified(
        await postIdentity<AuthState>(useRecovery ? '/auth/mfa/recovery' : '/auth/mfa/verify', { code: textValue(data, 'code').trim() }),
      )}>
        <Field label={useRecovery ? 'Recovery code' : 'Six-digit authenticator code'} name="code" minLength={useRecovery ? 43 : 6}
          maxLength={useRecovery ? 43 : 6} autoComplete="one-time-code" inputMode={useRecovery ? 'text' : 'numeric'} />
      </Form>}
      {mode !== 'mfa_enrollment_required' && <button type="button" className="secondary" onClick={() => setUseRecovery((value) => !value)}>
        {useRecovery ? 'Use an authenticator code' : 'Use a recovery code'}</button>}
    </>}
  </Card>
}
