import { useState } from 'react'
import { Link } from 'react-router'
import { updateIdentity, type Session } from '../../api/identity'
import { usePortalResource } from '../../api/usePortalResource'
import { FeedbackState, PageHeader, StatusBadge } from '../../app/ui'
import { Card, Field, Form, textValue } from '../identity/forms'
import { formatIndiaTime, type ApplicationSummary } from './Applications'

type Profile = {
  fullName: string
  email: string
  dateOfBirth: string | null
  mobile: string | null
  addressLine1: string | null
  addressLine2: string | null
  city: string | null
  state: string | null
  pinCode: string | null
  maskedPan: string | null
  aadhaarLast4: string | null
  employmentType: string | null
  annualIncomeInr: string | null
  emailUpdatesEnabled: boolean
  isComplete: boolean
}

type ProfileOptions = { states: string[]; employmentTypes: string[] }

function pick(data: FormData, name: string) { return textValue(data, name).trim() }
function optional(data: FormData, name: string) { return pick(data, name) || null }

function SelectField({ label, name, choices, initial, required }: {
  label: string; name: string; choices: string[]; initial: string | null; required?: boolean
}) {
  return <label className="field">{label}<select name={name} defaultValue={initial ?? ''} required={required}>
    <option value="">Select an option</option>
    {choices.map((value) => <option key={value}>{value}</option>)}
  </select></label>
}

export function CustomerDashboard({ session }: { session: Session }) {
  const profile = usePortalResource<Profile>('/me/profile')
  const [revision, setRevision] = useState(0)
  const applications = usePortalResource<ApplicationSummary[]>('/applications', revision)
  const firstName = session.fullName.trim().split(/\s+/)[0]
  const needsProfile = profile?.value?.isComplete === false
  const requested = applications?.value?.find((item) => item.status === 'INFO_REQUESTED')
  return <>
    <section className="dashboard-intro">
      <div><h1>Welcome, {firstName}</h1><p>Manage your applications and follow their progress.</p>
        <Link className="button light" to="/products">Explore products <span aria-hidden="true">↗</span></Link>
      </div>
      <aside className="dashboard-next">
        {!profile ? <p role="status">Checking application profile…</p> : profile.error ?
          <><h2>Application profile</h2><p>Profile status is unavailable.</p><Link to="/profile">Open profile <span aria-hidden="true">→</span></Link></> :
          requested ? <><h2>Information requested</h2><p>{requested.productName} · {requested.referenceNo}</p>
            <Link to={`/applications/${requested.id}`}>Review request <span aria-hidden="true">→</span></Link></> :
          <><h2>{needsProfile ? 'Complete your profile' : 'Application profile ready'}</h2>
            <p>{needsProfile ? 'Add your profile details before submitting an application.' : 'Your required application details are saved.'}</p>
            <Link to="/profile">{needsProfile ? 'Complete profile' : 'View profile'} <span aria-hidden="true">→</span></Link></>}
      </aside>
    </section>
    <div className="dashboard-grid">
      <Card title="Recent applications" className="recent-applications">
        {!applications ? <FeedbackState kind="loading" title="Loading applications…" /> : applications.error ?
          <FeedbackState kind="error" title="Applications could not be loaded." action={<button type="button" className="secondary"
            onClick={() => setRevision((value) => value + 1)}>Try again</button>} /> : applications.value?.length ?
          <ul className="activity-list">{applications.value.slice(0, 4).map((item) => <li key={item.id}>
            <Link to={`/applications/${item.id}`}><span className="record-icon" aria-hidden="true">↗</span>
              <div><strong>{item.productName}</strong><small>{item.referenceNo} · {formatIndiaTime(item.updatedAt)}</small></div>
              <StatusBadge value={item.status} />
            </Link>
          </li>)}</ul> : <FeedbackState title="No applications yet" detail="Start by choosing a product from the catalogue." />}
        <Link className="panel-footer-link" to="/applications">View all applications <span aria-hidden="true">→</span></Link>
      </Card>
      <Card title="Account & support">
        <ul className="link-list">
          <li><Link to="/tickets">Support tickets <span aria-hidden="true">→</span></Link></li>
          <li><Link to="/notifications">Updates <span aria-hidden="true">→</span></Link></li>
          <li><Link to="/security">Account security <span aria-hidden="true">→</span></Link></li>
        </ul>
      </Card>
    </div>
  </>
}

export function CustomerProfile() {
  const profile = usePortalResource<Profile>('/me/profile')
  const options = usePortalResource<ProfileOptions>('/me/profile/options')
  if (!profile || !options) return <FeedbackState kind="loading" title="Loading your profile…" />
  if (!profile.value || !options.value) return <FeedbackState kind="error" title="Your profile could not be loaded."
    action={<button type="button" className="secondary" onClick={() => window.location.reload()}>Try again</button>} />
  return <ProfileEditor initial={profile.value} options={options.value} />
}

function ProfileEditor({ initial, options }: { initial: Profile; options: ProfileOptions }) {
  const [saved, setSaved] = useState(initial)
  const [draft, setDraft] = useState(initial)
  const [revision, setRevision] = useState(0)
  const [samplePan, setSamplePan] = useState('')
  const [notice, setNotice] = useState('')
  const [preferenceNotice, setPreferenceNotice] = useState('')

  function fillSample() {
    const seed = crypto.getRandomValues(new Uint16Array(3))
    const letters = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ'
    const ending = `${seed[2] % 10000}`.padStart(4, '0')
    setSamplePan(`ZZZ${letters[seed[0] % 26]}${letters[seed[1] % 26]}${ending}Z`)
    setDraft({ ...saved, dateOfBirth: '1992-04-15', mobile: '+919000000000', addressLine1: '100 Fictional Lane',
      addressLine2: null, city: 'Pune', state: 'Maharashtra', pinCode: '411001', aadhaarLast4: null,
      employmentType: 'Salaried', annualIncomeInr: '400000.00' })
    setNotice('Profile details filled in. Review them before saving.')
    setRevision((value) => value + 1)
  }

  async function save(fields: FormData) {
    const updated = await updateIdentity<Profile>('/me/profile', 'PUT', {
      fullName: pick(fields, 'fullName'), dateOfBirth: pick(fields, 'dateOfBirth'), mobile: pick(fields, 'mobile'),
      addressLine1: pick(fields, 'addressLine1'), addressLine2: optional(fields, 'addressLine2'), city: pick(fields, 'city'),
      state: pick(fields, 'state'), pinCode: pick(fields, 'pinCode'), pan: optional(fields, 'pan'), aadhaarLast4: optional(fields, 'aadhaarLast4'),
      employmentType: optional(fields, 'employmentType'), annualIncomeInr: optional(fields, 'annualIncomeInr'),
    })
    setSaved((current) => ({ ...updated, emailUpdatesEnabled: current.emailUpdatesEnabled }))
    setDraft(updated)
    setSamplePan('')
    setRevision((value) => value + 1)
    setNotice(updated.isComplete ? 'Profile saved. Application details are complete.' : 'Profile saved. Add PAN, employment, and income before applying.')
  }

  return <><PageHeader title="Customer profile" description="Complete your contact, identity and employment details using a test identity."
    actions={<button className="secondary" type="button" onClick={fillSample}>Use training profile</button>} />
  <div className="settings-grid profile-grid">
    <Card title="Personal details">
      {notice && <p role="status" className="profile-status">{notice}</p>}
      <Form key={revision} submit="Save profile" onSubmit={save}>
        <Field label="Full name" name="fullName" defaultValue={draft.fullName} minLength={2} maxLength={100} />
        <div className="form-columns">
          <Field label="Date of birth" name="dateOfBirth" type="date" defaultValue={draft.dateOfBirth ?? ''} />
          <Field label="Indian mobile number" name="mobile" type="tel" defaultValue={draft.mobile ?? ''} maxLength={20} />
        </div>
        <h3 className="form-section">Address</h3><Field label="Address line 1" name="addressLine1" defaultValue={draft.addressLine1 ?? ''} maxLength={200} />
        <Field label="Address line 2 (optional)" name="addressLine2" defaultValue={draft.addressLine2 ?? ''} maxLength={200} required={false} />
        <div className="form-columns">
          <Field label="City" name="city" defaultValue={draft.city ?? ''} maxLength={100} />
          <Field label="PIN code" name="pinCode" defaultValue={draft.pinCode ?? ''} inputMode="numeric" pattern="[0-9]{6}" maxLength={6} />
        </div>
        <SelectField name="state" label="State or union territory" choices={options.states} initial={draft.state} required />
        <div className="form-section"><h3>Application details</h3><p>PAN, employment type and income are required before submission.</p></div>
        <div className="form-columns">
          <Field label={saved.maskedPan ? 'Replace test PAN' : 'Test PAN'} name="pan" defaultValue={samplePan}
            autoComplete="off" pattern="[A-Za-z]{5}[0-9]{4}[A-Za-z]" maxLength={10} required={false} />
          <Field label="Aadhaar last four (optional)" name="aadhaarLast4" defaultValue={draft.aadhaarLast4 ?? ''}
            inputMode="numeric" pattern="[0-9]{4}" maxLength={4} required={false} />
        </div>
        {saved.maskedPan && <p>Saved PAN <strong>{saved.maskedPan}</strong></p>}
        <div className="form-columns">
          <SelectField name="employmentType" label="Employment type" choices={options.employmentTypes} initial={draft.employmentType} />
          <Field label="Annual income (INR)" name="annualIncomeInr" defaultValue={draft.annualIncomeInr ?? ''}
            inputMode="decimal" pattern="[0-9]+([.][0-9]{1,2})?" maxLength={19} required={false} />
        </div>
      </Form>
    </Card>
    <Card title="Contact preferences">
      <dl className="account-details"><dt>Verified email</dt><dd>{saved.email}</dd></dl>
      <Link to="/security">Change verified email</Link>
      <Form variant="secondary" submit="Save preferences" onSubmit={async (fields) => {
        const preferences = await updateIdentity<{ emailUpdatesEnabled: boolean }>('/me/notification-preferences', 'PATCH', {
          emailUpdatesEnabled: fields.has('emailUpdatesEnabled'),
        })
        setSaved((current) => ({ ...current, ...preferences }))
        setPreferenceNotice('Email preference saved.')
      }}>
        <label className="check-field"><input name="emailUpdatesEnabled" type="checkbox" defaultChecked={saved.emailUpdatesEnabled} />
          Email me about application and support updates
        </label>
      </Form>
      {preferenceNotice && <p className="notice" role="status">{preferenceNotice}</p>}
    </Card>
  </div></>
}
