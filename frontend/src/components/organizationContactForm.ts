import type { OrganizationContact, OrganizationProfile } from '../services/api'

type FormState = { saved: OrganizationProfile; draft: OrganizationContact } | null
type FormAction =
  | { type: 'loaded'; profile: OrganizationProfile }
  | { type: 'edit'; field: keyof OrganizationContact; value: string }
  | { type: 'cancel' }

function contactOf(profile: OrganizationProfile): OrganizationContact {
  const { fiscalAddress, postalCode, city, province, countryCode, phone, email } = profile
  return { fiscalAddress, postalCode, city, province, countryCode, phone, email }
}

export function organizationContactReducer(state: FormState, action: FormAction): FormState {
  if (action.type === 'loaded') return { saved: action.profile, draft: contactOf(action.profile) }
  if (!state) return state
  if (action.type === 'cancel') return { ...state, draft: contactOf(state.saved) }
  return { ...state, draft: { ...state.draft, [action.field]: action.value } }
}
