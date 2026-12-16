export type Role = 'Customer' | 'Admin' | 'SupportAgent' | 'OpsReviewer'

export type Session = {
  role: Role
  fullName: string
  email: string
  mfaEnabled: boolean
  recentlyVerified: boolean
  verificationExpiresAt: string | null
}

export type AuthState = {
  status: 'authenticated' | 'mfa_required' | 'mfa_enrollment_required'
  role?: Role
  recoveryCodes?: string[]
}

export type StaffSummary = {
  id: string
  fullName: string
  email: string
  role: Role
  team: string
  isLead: boolean
  isActive: boolean
  status: 'ACTIVE' | 'INVITED' | 'INVITATION_EXPIRED' | 'DEACTIVATED'
}

export type AuditSummary = {
  id: string
  occurredAt: string
  actorRole: string
  action: string
  entityType: string
  entityId: string | null
  correlationId: string
}

const problemMessages: Record<string, string> = {
  AUTH_INVALID: 'These credentials could not be verified.',
  SESSION_UNAVAILABLE: 'Your session has ended. Sign in again.',
  MFA_INVALID: 'That code was invalid or already used. Try an unused code.',
  MFA_CHALLENGE_REQUIRED: 'This verification has expired. Sign in again.',
  MFA_ALREADY_ENABLED: 'An authenticator is already enabled.',
  STEP_UP_REQUIRED: 'Confirm your identity in Account security, then try again.',
  TOKEN_INVALID: 'This link is invalid, expired, or already used.',
  CSRF_INVALID: 'The security token expired. Try again.',
  PASSWORD_POLICY: 'Choose a less common password with 12 to 128 characters.',
  EMAIL_UNAVAILABLE: 'This address is unavailable.',
  STAFF_INACTIVE: 'This staff account is inactive.',
  SELF_ADMIN_CHANGE: 'Another administrator must make this change.',
  PAN_UNAVAILABLE: 'This test PAN is already in use. Generate a different training profile.',
  ACTIVE_APPLICATION_EXISTS: 'You already have an active application for this product. Open it from My applications.',
  APPLICATION_CHANGED: 'This application changed. Refresh the page before trying again.',
  APPLICATION_STATE_INVALID: 'This action is unavailable in the current application status.',
  PROFILE_INCOMPLETE: 'Complete your customer profile before submitting.',
  AGE_NOT_ELIGIBLE: 'Your profile does not meet this product’s minimum age.',
  KYC_PENDING: 'Upload every required document and wait for Scan passed before submitting.',
  KYC_VERIFICATION_REQUIRED: 'Verify every current mandatory document before approving.',
  REQUESTED_FIELDS_ONLY: 'You can edit only the fields in the open information request.',
  REQUESTED_INFORMATION_PENDING: 'Save the requested changes and confirm the requested profile fields before resubmitting.',
  REVIEW_REASSIGNMENT_PENDING: 'A reviewer must be reassigned before you can resubmit.',
  INFO_REQUEST_INVALID: 'Enter a message and choose at least one valid field or document.',
  INFO_REQUEST_INCLUDE_REQUIRED_DOCUMENTS: 'Request replacements for all mandatory documents that need correction.',
  REVIEW_DECISION_INVALID: 'Choose a valid decision and include an approved reason for rejection.',
  DOCUMENT_VERDICT_UNAVAILABLE: 'Only a current document that passed scanning can be verified or rejected during review.',
  DOCUMENT_REJECTION_INVALID: 'Choose a valid document rejection reason.',
  DOCUMENT_ATTEMPTS_EXHAUSTED: 'All three upload attempts have been used for this document.',
  DOCUMENT_SCAN_PENDING: 'Wait for the current scan to finish before changing this document.',
  DEMO_SAMPLE_REQUIRED: 'Choose a listed practice file for this document type.',
  KYC_FILE_RESTRICTION: 'Choose a PDF, JPEG or PNG file from 1 byte to 5 MB.',
  KYC_STORAGE_UNAVAILABLE: 'Document storage is temporarily unavailable. Try finishing the upload again.',
  UPLOAD_NOT_FOUND: 'The uploaded file is not available yet. Finish the direct upload and try again.',
  UPLOAD_EXPIRED: 'The upload link expired. Start a replacement upload.',
  UPLOAD_METADATA_MISMATCH: 'The uploaded file did not match the selected file.',
  HTTP_429: 'Too many requests. Wait a minute and try again.',
  HTTP_403: 'Your role does not have access to this page.',
  TICKET_ACTIVE_LIMIT: 'You can have up to five active support tickets.',
  TICKET_CHANGED: 'This ticket changed. Refresh it before trying again.',
  TICKET_STATE_INVALID: 'This action is unavailable in the current ticket status.',
  TICKET_INPUT_INVALID: 'Enter a subject and message, and choose a category.',
  TICKET_PRIORITY_INVALID: 'Choose a permitted priority for this ticket.',
  TICKET_ESCALATION_EXISTS: 'An equivalent escalation is already open.',
  REVIEW_ESCALATION_UNAVAILABLE: 'The linked application is unavailable for reviewer escalation.',
  COMPLAINT_REPLY_REQUIRED: 'Reply to the customer before resolving a complaint.',
  ASSISTANT_SYNTHETIC_ONLY: 'This conversation requires a manual reply.',
  ASSISTANT_RUNNING: 'An analysis is already running for this ticket.',
  ASSISTANT_COOLDOWN: 'Wait 30 seconds between analysis attempts.',
  ASSISTANT_DAILY_CAP: 'The daily analysis allowance has been used.',
  ASSISTANT_STALE: 'The ticket or analysis changed. Refresh and analyze again.',
  ASSISTANT_ACTION_UNAVAILABLE: 'This suggestion is unavailable in the current ticket state.',
}

export class PortalError extends Error {
  constructor(readonly status: number, message: string, readonly code?: string) {
    super(message)
  }
}

async function errorFrom(response: Response) {
  const problem: { code?: string; errors?: Record<string, string[]> } = await response.json().catch(() => ({}))
  if (problem.code === 'EVALUATOR_ACCESS_REQUIRED') {
    window.location.reload()
    return new PortalError(response.status, 'Your evaluator session expired. Reopen the portal to continue.', problem.code)
  }
  const fields = problem.errors && Object.values(problem.errors).flat().join(' ')
  return new PortalError(response.status, fields || problemMessages[problem.code ?? ''] ||
    (response.status === 401 ? 'Sign in to continue.' : 'The portal could not complete this request.'), problem.code)
}

type PortalMethod = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE'

async function request(path: string, method: PortalMethod, data?: unknown): Promise<Response> {
  const headers = new Headers({ Accept: 'application/json' })
  if (method !== 'GET') {
    const bootstrap = await fetch('/api/v1/auth/csrf', { cache: 'no-store' })
    if (!bootstrap.ok) throw await errorFrom(bootstrap)
    const { token } = await bootstrap.json() as { token: string }
    headers.set('X-CSRF-Token', token)
    if (data !== undefined) headers.set('Content-Type', 'application/json')
  }
  return fetch(`/api/v1${path}`, {
    method, cache: 'no-store', headers,
    body: data === undefined ? undefined : JSON.stringify(data),
  })
}

let refreshing: Promise<boolean> | undefined

function refresh(): Promise<boolean> {
  refreshing ??= request('/auth/refresh', 'POST').then((response) => response.ok)
    .finally(() => { refreshing = undefined })
  return refreshing
}

async function callIdentityApi<T>(path: string, method: PortalMethod, data?: unknown, authenticated = false): Promise<T> {
  let response = await request(path, method, data)
  if (response.status === 401 && authenticated) {
    const problem: { code?: string } = await response.clone().json().catch(() => ({}))
    if ((!problem.code || problem.code === 'HTTP_401') && await refresh()) {
      response = await request(path, method, data)
    }
  }
  if (!response.ok) throw await errorFrom(response)
  return response.headers.get('Content-Type')?.includes('application/json') ? await response.json() as T : undefined as T
}

export function getIdentity<T>(path: string) {
  return callIdentityApi<T>(path, 'GET', undefined, true)
}

export function postIdentity<T = void>(path: string, data?: unknown, authenticated = false) {
  return callIdentityApi<T>(path, 'POST', data, authenticated)
}

export function getPublic<T>(path: string) {
  return callIdentityApi<T>(path, 'GET')
}

export function updateIdentity<T>(path: string, method: 'PUT' | 'PATCH' | 'DELETE', data?: unknown) {
  return callIdentityApi<T>(path, method, data, true)
}
