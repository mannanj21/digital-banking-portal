import { useEffect, useState } from 'react'
import { BrowserRouter, Link, Route, Routes } from 'react-router'
import { getPortalHealth, type PortalHealth } from '../api/health'
import { CustomerDashboard, CustomerProfile } from '../features/customers/Profile'
import { ApplicationDetail, ApplicationUpdates, MyApplications, NewApplication } from '../features/customers/Applications'
import { ProductCatalogue, ProductDetails } from '../features/customers/Products'
import { EmailLink, ForgotPassword, Login, Mfa, Register } from '../features/identity/forms'
import { AuditAdmin, Authenticated, Browse, Dashboard, GuestEntry, Security, StaffAdmin } from '../features/identity/secured'
import { ReviewDetail, ReviewQueue } from '../features/reviewer/Review'
import { NewTicket, ReviewerEscalations, TicketDetail, Tickets } from '../features/tickets/Tickets'
import { FeedbackState, PublicLayout } from './ui'

const statusText = {
  checking: 'Checking availability…',
  healthy: 'Portal online',
  unavailable: 'Portal unavailable',
}

const homeQuestions = [
  {
    question: 'Can I finish my application later?',
    answer: 'Yes. Save it as a draft and return to it from My applications when you’re ready.',
  },
  {
    question: 'Which documents should I upload?',
    answer: 'Open a product to see its document requirements. In this training portal, choose the practice files provided in the uploader.',
  },
  {
    question: 'What does “Scan passed” mean?',
    answer: 'The file passed the upload checks. Once you submit the application, a reviewer checks whether the document meets the requirements.',
  },
  {
    question: 'What if I’m stuck on an application?',
    answer: 'Open the application and choose Get support for this application. That links your question to the right application. You can follow replies in Support tickets.',
  },
]

export function App() {
  return <BrowserRouter>
        <Routes>
          <Route element={<PublicLayout />}><Route path="/" element={<GuestEntry><Home /></GuestEntry>} /></Route>
          <Route element={<PublicLayout access />}>
            <Route path="/login" element={<GuestEntry><Login /></GuestEntry>} />
            <Route path="/register" element={<Register />} />
            <Route path="/forgot-password" element={<ForgotPassword />} />
            <Route path="/verify-email" element={<EmailLink key="verify" kind="verify" />} />
            <Route path="/reset-password" element={<EmailLink key="reset" kind="reset" />} />
            <Route path="/accept-invite" element={<EmailLink key="invite" kind="invite" />} />
            <Route path="/mfa" element={<Mfa />} />
          </Route>
          <Route path="/dashboard" element={<Authenticated>{(session) => session.role === 'Customer'
            ? <CustomerDashboard session={session} /> : <Dashboard session={session} />}</Authenticated>} />
          <Route path="/profile" element={<Authenticated role="Customer">{() => <CustomerProfile />}</Authenticated>} />
          <Route path="/products" element={<Browse><ProductCatalogue /></Browse>} />
          <Route path="/products/:id" element={<Browse><ProductDetails /></Browse>} />
          <Route path="/applications" element={<Authenticated role="Customer">{() => <MyApplications />}</Authenticated>} />
          <Route path="/applications/new" element={<Authenticated role="Customer">{() => <NewApplication />}</Authenticated>} />
          <Route path="/applications/:id" element={<Authenticated role="Customer">{() => <ApplicationDetail />}</Authenticated>} />
          <Route path="/notifications" element={<Authenticated>{(session, updates) =>
            <ApplicationUpdates role={session.role} unread={updates.unread} onRead={updates.refresh} />
          }</Authenticated>} />
          <Route path="/tickets" element={<Authenticated role="Customer">{() => <Tickets />}</Authenticated>} />
          <Route path="/tickets/new" element={<Authenticated role="Customer">{() => <NewTicket />}</Authenticated>} />
          <Route path="/tickets/:id" element={<Authenticated role="Customer">{() => <TicketDetail />}</Authenticated>} />
          <Route path="/agent" element={<Authenticated role="SupportAgent">{() => <Tickets agent />}</Authenticated>} />
          <Route path="/agent/tickets" element={<Authenticated role="SupportAgent">{() => <Tickets agent />}</Authenticated>} />
          <Route path="/agent/tickets/:id" element={<Authenticated role="SupportAgent">{() => <TicketDetail agent />}</Authenticated>} />
          <Route path="/review" element={<Authenticated role="OpsReviewer">{() => <ReviewQueue />}</Authenticated>} />
          <Route path="/review/:id" element={<Authenticated role="OpsReviewer">{() => <ReviewDetail />}</Authenticated>} />
          <Route path="/review/escalations" element={<Authenticated role="OpsReviewer">{() => <ReviewerEscalations />}</Authenticated>} />
          <Route path="/security" element={<Authenticated>{(session) => <Security session={session} />}</Authenticated>} />
          <Route path="/admin/staff" element={<Authenticated role="Admin">{(session) => <StaffAdmin session={session} />}</Authenticated>} />
          <Route path="/admin/audit" element={<Authenticated role="Admin">{() => <AuditAdmin />}</Authenticated>} />
          <Route path="*" element={<PublicLayout><FeedbackState kind="error" title="Page unavailable"
            action={<Link to="/">Return to the portal</Link>} /></PublicLayout>} />
        </Routes>
  </BrowserRouter>
}

function Home() {
  const [status, setStatus] = useState<PortalHealth | 'checking'>('checking')
  const [checks, setChecks] = useState(0)

  useEffect(() => {
    const request = new AbortController()
    void getPortalHealth(request.signal).then(
      (result) => { if (!request.signal.aborted) setStatus(result) },
      () => { if (!request.signal.aborted) setStatus('unavailable') },
    )
    return () => request.abort()
  }, [checks])

  return (
    <>
      <section className="home-hero" aria-labelledby="welcome-title">
        <div className="home-content welcome-guide">
          <div className="welcome-intro">
            <h1 id="welcome-title">Apply online.<br />Stay up to date.</h1>
            <p>Explore savings accounts, fixed deposits, credit cards and personal loans. Apply when you’re ready and follow your progress in one place.</p>
            <nav className="form-links" aria-label="Get started"><Link className="button light" to="/products">Explore products</Link>
              <Link className="welcome-register" to="/register">Create an account →</Link></nav>
            <section className="availability" aria-label="Service status">
              <div className="availability-row">
                <p className="status" data-status={status} role="status">
                  <span className="status-dot" aria-hidden="true" />{statusText[status]}
                </p>
                {status === 'unavailable' && (
                  <button className="secondary" type="button" onClick={() => {
                    setStatus('checking')
                    setChecks((count) => count + 1)
                  }}>Check again</button>
                )}
              </div>
            </section>
          </div>
          <section className="welcome-steps" aria-labelledby="welcome-steps-title">
            <h2 id="welcome-steps-title">How to apply</h2>
            <ol>
              <li><strong>Find a product that fits</strong>
                <p>Open <b>Products</b> to check eligibility and see which documents you’ll need.</p></li>
              <li><strong>Prepare and submit your application</strong>
                <p>Complete your profile, save a draft and upload the required files. Once the scans pass, submit it for review.</p></li>
              <li><strong>Follow progress and respond</strong>
                <p>Open <b>My applications</b> to see decisions or requests for corrections. Send any requested changes from the application.</p></li>
            </ol>
          </section>
        </div>
      </section>
      <section className="home-faq" aria-labelledby="home-faq-title">
        <div className="home-content home-faq-layout">
          <h2 id="home-faq-title">Frequently asked questions</h2>
          <div className="home-faq-list">
            {homeQuestions.map(({ question, answer }) => (
              <details key={question}>
                <summary>{question}<span className="home-faq-icon" aria-hidden="true" /></summary>
                <p>{answer}</p>
              </details>
            ))}
          </div>
        </div>
      </section>
    </>
  )
}
