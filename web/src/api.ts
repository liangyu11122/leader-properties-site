export interface PropertySummary {
  id: number
  slug: string
  externalId: string
  listingType: 'sale' | 'rent'
  status: 'current' | 'sold' | 'leased' | 'withdrawn'
  underOffer: boolean
  propertyType: string
  streetAddress: string | null
  suburb: string
  state: string
  postcode: string
  suburbSlug: string
  fullAddress: string
  priceText: string
  price: number | null
  bedrooms: number | null
  bathrooms: number | null
  carSpaces: number | null
  landAreaSqm: number | null
  headline: string | null
  imageUrl: string | null
  nextInspectionStart: string | null
  nextInspectionEnd: string | null
  auctionDateTime: string | null
  availableFrom: string | null
  isNew: boolean
}

export interface Inspection { start: string; end: string }
export interface Agent { name: string; phone: string | null; mobile: string | null; email: string | null; photoUrl: string | null }

export interface PropertyDetail extends PropertySummary {
  description: string | null
  features: string[]
  images: string[]
  imageThumbs: string[]
  floorplans: string[]
  inspections: Inspection[]
  agents: Agent[]
  latitude: number | null
  longitude: number | null
  bond: number | null
  buildingAreaSqm: number | null
  soldPrice: number | null
  soldDate: string | null
}

export interface Paged<T> { items: T[]; total: number; page: number; pageSize: number; totalPages: number }

export interface MixItem { label: string; count: number; percent: number }
export interface SuburbSummary { slug: string; suburb: string; state: string; postcode: string; forSale: number; forRent: number }
export interface SuburbDetail extends SuburbSummary {
  profile: {
    summary: string | null; population: number | null; medianAge: number | null
    ownerOccupiedPercent: number | null; rentersPercent: number | null; highlights: string[]
  } | null
  stats: {
    soldCount: number; medianSalePrice: number | null; minSalePrice: number | null; maxSalePrice: number | null
    medianWeeklyRent: number | null; medianSoldPrice: number | null; averageBedrooms: number | null
    propertyTypes: MixItem[]; bedrooms: MixItem[]
  }
  latitude: number | null
  longitude: number | null
  listings: PropertySummary[]
}

export interface Filters { suburbs: { suburb: string; state: string; postcode: string }[]; propertyTypes: string[] }
export interface TeamListing { id: number; slug: string; fullAddress: string; listingType: string; status: string }
export interface TeamMember { id: string; name: string; email: string; phone: string; photo?: string | null; listings?: TeamListing[] }
export interface SiteInfo { name: string; contact: { address: string; phone: string; email: string }; team: TeamMember[]; previewReadOnly?: boolean }
export interface Suggestion { type: string; label: string; value: string; slug: string | null }

export interface SyncRun {
  id: number; startedUtc: string; finishedUtc: string | null; trigger: string; source: string; success: boolean
  filesFound: number; filesProcessed: number; filesFailed: number; listingsUpserted: number; message: string | null
  listingsSkippedStale: number; filesTooNew: number; imagesStored: number; imagesMissing: number
}
export interface SyncStatus { running: boolean; listings: number; currentListings: number; imagesMissing: number; recentRuns: SyncRun[] }

export type SchoolCategory = 'primary' | 'secondary' | 'private' | 'childcare'
export interface SchoolItem {
  name: string; category: SchoolCategory; sector: string | null; level: string | null
  yearRange: string | null; gender: string | null; distanceKm: number | null; inCatchment: boolean
}
export interface SchoolsInfo { available: boolean; addressHidden: boolean; items: SchoolItem[]; attribution: string; disclaimer: string }

export interface NearbyItem {
  id: string; category: string; subcategory: string; label: string; name: string; distanceM: number | null; walkMinutes: number | null
  lat: number | null; lng: number | null; inCatchment: boolean; sector: string | null; level: string | null
  yearRange: string | null; gender: string | null; source: string; detail: string | null
}
export interface NearbyGroup { category: string; label: string; items: NearbyItem[] }
export type NearbyStatus = 'ready' | 'pending' | 'hidden-address' | 'hidden-by-agent' | 'no-coordinates'
export interface NearbyInfo {
  available: boolean; addressHidden: boolean; hiddenByAgent: boolean; status: NearbyStatus; lat: number | null; lng: number | null
  groups: NearbyGroup[]; map: { tileUrl: string; attribution: string }; attributions: string[]; disclaimer: string
}
export interface NearbyAdminStatus {
  enriched: number; pending: number; failed: number; noCoordinates: number; cellsOk: number; cellsFailed: number; places: number; running: boolean
  lastPass: { startedUtc: string; finishedUtc: string | null; listings: number; cellsFetched: number; cellsFailed: number; message: string | null } | null
}

export interface MailMessage { id: number; kind: string; relatedReference: string | null; to: string; subject: string; status: string; attempts: number; lastError: string | null; deliveredVia: string | null; createdUtc: string; sentUtc: string | null }
export interface MailStatus {
  mode: string; smtpConfigured: boolean; smtpHost: string; smtpPort: number; from: string; defaultTo: string; redirectAllTo: string | null; applicantConfirmation: boolean
  pending: number; sent: number; failed: number
  messages: MailMessage[]
  enquiries: { id: number; kind: string; name: string; email: string; createdUtc: string }[]
  applications: { id: number; reference: string; propertyAddress: string; fullName: string; createdUtc: string }[]
}

export interface MailDelivery {
  ok: boolean; mode: string; problems: string[]; unsent: number; pending: number; failed: number; savedAsFiles: number
  lastError: string | null; lastErrorUtc: string | null
}

export interface MailSettings {
  mode: 'Smtp' | 'Pickup' | 'Off'
  host: string; port: number; security: 'StartTls' | 'SslOnConnect' | 'None'; username: string
  passwordSet: boolean; passwordNeedsReentry: boolean
  fromAddress: string; fromName: string; defaultTo: string; cc: string | null; redirectAllTo: string | null
  sendApplicantConfirmation: boolean; sendEnquirerConfirmation: boolean
  delivery: MailDelivery
  source: 'configuration' | 'settings'; updatedUtc: string | null; updatedBy: string | null
  testRecipient: string | null
  warnings: string[]
  recentChanges: { atUtc: string; actor: string; action: string; detail: string | null }[]
}
export interface MailSettingsInput {
  mode: string; host: string; port: number; security: string; username: string
  password?: string | null; clearPassword?: boolean
  fromAddress: string; fromName: string; defaultTo: string; cc: string; redirectAllTo: string; sendApplicantConfirmation: boolean; sendEnquirerConfirmation: boolean
}
export interface MailTestResult { ok: boolean; mode: string; to: string[]; redirected: boolean; detail: string | null; error: string | null; note: string | null }

export interface FeedRun {
  startedUtc: string; finishedUtc: string | null; success: boolean; trigger: string; source: string
  filesFound: number; filesProcessed: number; filesFailed: number; listingsUpserted: number; message: string | null
}
export interface FeedSettings {
  source: 'Sftp' | 'Local'
  host: string; port: number; username: string; remotePath: string; intervalMinutes: number
  passwordSet: boolean; passwordNeedsReentry: boolean
  deleteRemoteAfterProcessing: boolean
  localFolder: { path: string; exists: boolean; files: number }
  origin: 'configuration' | 'settings'; updatedUtc: string | null; updatedBy: string | null
  running: boolean; listings: number; lastRun: FeedRun | null
  warnings: string[]
  recentChanges: { atUtc: string; actor: string; action: string; detail: string | null }[]
}
export interface FeedSettingsInput {
  source: string; host: string; port: number; username: string; remotePath: string; intervalMinutes: number
  password?: string | null; clearPassword?: boolean
}
export interface FeedTestResult { ok: boolean; source: string; files: number; feedFiles: number; sample: string[]; error: string | null }

export interface StaffUser {
  id: number; email: string; displayName: string; role: 'Admin' | 'Agent'; isActive: boolean
  mustChangePassword: boolean; createdUtc: string; lastLoginUtc: string | null
}
export interface StaffUserWithPassword { user: StaffUser; temporaryPassword: string }
export interface SuburbProfileInput {
  suburb: string; state: string; postcode: string; summary: string | null; population: number | null; medianAge: number | null
  ownerOccupiedPercent: number | null; rentersPercent: number | null; highlights: string[]
}

export type SearchParams = Record<string, string | number | undefined | null>

function qs(params: SearchParams) {
  const u = new URLSearchParams()
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null && v !== '') u.set(k, String(v))
  const s = u.toString()
  return s ? `?${s}` : ''
}

export class ApiError extends Error {
  status: number
  fields?: Record<string, string>
  constructor(message: string, status: number, fields?: Record<string, string>) {
    super(message)
    this.status = status
    this.fields = fields
  }
}

const TRANSIENT = new Set([502, 503, 504])
const RETRY_BUDGET_MS = 15000
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms))

// A restarting API shows up as 502/503/504 (from the dev proxy or a gateway) or a network error; GETs are safe to retry for a short while.
async function request<T>(url: string, init?: RequestInit): Promise<T> {
  const isGet = !init?.method || init.method.toUpperCase() === 'GET'
  const started = Date.now()
  let delay = 400
  for (;;) {
    let res: Response | null = null
    try { res = await fetch(url, init) } catch { res = null }
    const transient = res === null || TRANSIENT.has(res.status)
    if (transient && isGet && Date.now() - started + delay < RETRY_BUDGET_MS) {
      await sleep(delay)
      delay = Math.min(delay * 1.6, 3000)
      continue
    }
    if (res === null) throw new ApiError("We couldn't reach the server. Please check your connection and try again.", 0)
    if (!res.ok) {
      let msg = ''
      let fields: Record<string, string> | undefined
      try { const body = await res.json(); if (body?.error) msg = body.error; fields = body?.errors } catch { /* not json */ }
      if (!msg) {
        msg = res.status === 404 ? 'We couldn\u2019t find that page.'
          : TRANSIENT.has(res.status) || res.status >= 500 ? 'We couldn\u2019t load this right now. Please try again in a moment.'
          : `Request failed (${res.status}).`
      }
      throw new ApiError(res.status === 429 ? 'Too many requests from this connection. Please try again later.' : msg, res.status, fields)
    }
    return res.status === 204 ? (undefined as T) : res.json()
  }
}

export interface AuthInfo {
  isAuthenticated: boolean
  role: 'admin' | 'agent' | 'guest'
  username: string | null
  displayName?: string | null
  email?: string | null
  mustChangePassword?: boolean
  csrfToken: string
}

// The CSRF token comes back from /api/auth/* and must be echoed on every state-changing admin call.
let csrfToken = ''
const track = (a: AuthInfo) => { csrfToken = a.csrfToken; return a }
const jsonPost = (url: string, body?: unknown) =>
  request<AuthInfo>(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrfToken },
    body: body === undefined ? undefined : JSON.stringify(body),
  }).then(track)

// Concurrent callers (StrictMode's double effect, several panels) share one request, so a cookie-less visitor gets a single token/cookie pair.
let meInFlight: Promise<AuthInfo> | null = null
const me = () => {
  if (!meInFlight) meInFlight = request<AuthInfo>('/api/auth/me').then(track).finally(() => { meInFlight = null })
  return meInFlight
}

// If two tabs raced and the stored token no longer matches the cookie, refresh the token once and retry. The CSRF check runs before the
// credentials are looked at, so the retry does not count against the login throttle. 401/429 are never retried.
const isCsrfRejection = (e: unknown) => e instanceof ApiError && e.status === 400 && /csrf/i.test(e.message)
const login = async (username: string, password: string) => {
  try { return await jsonPost('/api/auth/login', { username, password }) }
  catch (e) {
    if (!isCsrfRejection(e)) throw e
    await me()
    return jsonPost('/api/auth/login', { username, password })
  }
}

const csrfRetry = async (fn: () => Promise<AuthInfo>) => {
  try { return await fn() }
  catch (e) {
    if (!isCsrfRejection(e)) throw e
    await me()
    return fn()
  }
}

const sendJson = <T,>(url: string, method: string, body?: unknown) =>
  request<T>(url, { method, headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrfToken }, body: body === undefined ? undefined : JSON.stringify(body) })

export const api = {
  me,
  login,
  logout: () => jsonPost('/api/auth/logout'),
  changePassword: (currentPassword: string, newPassword: string) =>
    csrfRetry(() => jsonPost('/api/auth/change-password', { currentPassword, newPassword })),
  setupStatus: () => request<{ available: boolean }>('/api/setup/status'),
  setup: (body: { token: string; displayName: string; email: string; password: string }) =>
    csrfRetry(() => jsonPost('/api/setup', body)),
  properties: (p: SearchParams) => request<Paged<PropertySummary>>(`/api/properties${qs(p)}`),
  property: (id: string | number) =>
    /^\d+$/.test(String(id)) ? request<PropertyDetail>(`/api/properties/${id}`) : Promise.reject(new ApiError('Property not found.', 404)),
  schools: (id: string | number) => request<SchoolsInfo>(`/api/properties/${id}/schools`),
  nearby: (id: string | number) => request<NearbyInfo>(`/api/properties/${id}/nearby`),
  nearbyStatus: () => request<NearbyAdminStatus>('/api/admin/nearby/status'),
  nearbyEnrich: (force: boolean) =>
    request<{ started: boolean }>(`/api/admin/nearby/enrich${qs({ force: force ? 'true' : undefined })}`, { method: 'POST', headers: { 'X-CSRF-TOKEN': csrfToken } }),
  filters: () => request<Filters>('/api/properties/filters'),
  suggest: (q: string) => request<Suggestion[]>(`/api/properties/suggest${qs({ q })}`),
  suburb: (slug: string) => request<SuburbDetail>(`/api/suburbs/${encodeURIComponent(slug)}`),
  suburbs: () => request<SuburbSummary[]>('/api/suburbs'),
  site: () => request<SiteInfo>('/api/site'),
  enquire: (body: Record<string, string | undefined>) =>
    request<{ ok: boolean }>('/api/enquiries', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }),
  apply: (propertyId: number, form: FormData) => request<{ reference: string }>(`/api/properties/${propertyId}/applications`, { method: 'POST', body: form }),
  mailStatus: () => request<MailStatus>('/api/admin/mail'),
  mailDelivery: () => request<MailDelivery>('/api/admin/mail/delivery'),
  mailTest: (to?: string) => request<{ status: string; lastError: string | null }>('/api/admin/mail/test', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrfToken }, body: JSON.stringify({ to }) }),
  mailRetry: () => request<{ retried: number }>('/api/admin/mail/retry-failed', { method: 'POST', headers: { 'X-CSRF-TOKEN': csrfToken } }),
  mailSettings: () => request<MailSettings>('/api/admin/settings/mail'),
  saveMailSettings: (body: MailSettingsInput) =>
    request<MailSettings>('/api/admin/settings/mail', { method: 'PUT', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrfToken }, body: JSON.stringify(body) }),
  sendTestEmail: (to?: string) =>
    request<MailTestResult>('/api/admin/settings/mail/test', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrfToken }, body: JSON.stringify({ to: to || undefined }) }),
  syncStatus: () => request<SyncStatus>('/api/admin/sync/status'),
  feedSettings: () => request<FeedSettings>('/api/admin/settings/feed'),
  saveFeedSettings: (body: FeedSettingsInput) => sendJson<FeedSettings>('/api/admin/settings/feed', 'PUT', body),
  testFeed: (body?: FeedSettingsInput) => sendJson<FeedTestResult>('/api/admin/settings/feed/test', 'POST', body ?? {}),
  users: () => request<StaffUser[]>('/api/admin/users'),
  createUser: (body: { displayName: string; email: string; role: string }) => sendJson<StaffUserWithPassword>('/api/admin/users', 'POST', body),
  updateUser: (id: number, body: { role?: string; isActive?: boolean; displayName?: string }) => sendJson<StaffUser>(`/api/admin/users/${id}`, 'PUT', body),
  resetUserPassword: (id: number) => sendJson<StaffUserWithPassword>(`/api/admin/users/${id}/reset-password`, 'POST'),
  saveSuburbProfile: (slug: string, body: SuburbProfileInput) => sendJson<void>(`/api/admin/suburbs/${encodeURIComponent(slug)}/profile`, 'PUT', body),
  syncNow: (force: boolean) =>
    request<SyncRun>(`/api/admin/sync${qs({ force: force ? 'true' : undefined })}`, { method: 'POST', headers: { 'X-CSRF-TOKEN': csrfToken } }),
}
