export type InformationRequest = {
  id: string; message: string; requestedFields: string[]; requestedDocumentTypes: string[]
  completedFormFields: string[]; createdAt: string; waitingForReviewer: boolean
}

export type Rejection = { code: string; label: string }

export const profileFieldLabels: Record<string, string> = {
  'profile.fullName': 'Full name', 'profile.email': 'Verified email', 'profile.dateOfBirth': 'Date of birth',
  'profile.mobile': 'Mobile', 'profile.addressLine1': 'Address line 1', 'profile.addressLine2': 'Address line 2',
  'profile.city': 'City', 'profile.state': 'State or union territory', 'profile.pinCode': 'PIN code',
  'profile.pan': 'PAN', 'profile.aadhaarLast4': 'Aadhaar last four', 'profile.employmentType': 'Employment',
  'profile.annualIncomeInr': 'Annual income',
}
