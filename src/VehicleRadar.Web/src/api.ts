import { queryOptions, useQuery } from '@tanstack/react-query'

export class ApiError extends Error {
  constructor(public readonly status: number, public readonly detail?: string) {
    super(detail || 'Não foi possível concluir a solicitação.')
  }
}

export async function api<T>(path: string, init?: RequestInit): Promise<T> {
  const headers = new Headers(init?.headers)
  if (init?.body) headers.set('Content-Type', 'application/json')
  if (init?.method && !['GET', 'HEAD', 'OPTIONS'].includes(init.method.toUpperCase())) {
    headers.set('X-Radar-Request', '1')
  }
  headers.set('Accept', 'application/json')
  const response = await fetch(path, { ...init, headers, credentials: 'same-origin' })
  if (!response.ok) {
    const problem = await response.json().catch(() => null)
    const errors = problem?.errors
    const detail = Array.isArray(errors)
      ? errors.map(error => error.description || error).join(' ')
      : errors && typeof errors === 'object' ? Object.values(errors).flat().join(' ') : problem?.detail
    throw new ApiError(response.status, typeof detail === 'string' ? detail : undefined)
  }
  if (response.status === 204 || response.headers.get('Content-Length') === '0') return undefined as T
  const body = await response.text()
  return body ? JSON.parse(body) as T : undefined as T
}

export const json = (method: string, body: unknown): RequestInit => ({ method, body: JSON.stringify(body) })

export function explanation(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 401) return 'Entre na sua conta para continuar.'
    if (error.status === 403) return 'Sua conta não tem acesso a esta página.'
    if (error.status === 404) return 'O registro solicitado não foi encontrado.'
    if (error.status === 429) return 'Muitas solicitações. Aguarde alguns instantes e tente novamente.'
    if (error.detail && error.status < 500) return error.detail
    if (error.status === 400) return 'Confira os dados informados e tente novamente.'
    if (error.status === 409) return 'Já existe um registro com esses dados.'
  }
  return 'Não foi possível concluir esta operação. Tente novamente em instantes.'
}

export interface Listing {
  id: string
  make: string
  model: string
  version?: string | null
  year?: number | null
  price?: number | null
  mileage?: number | null
  city?: string | null
  state?: string | null
  sourceName: string
  isDemo: boolean
  imageUrl?: string | null
  score?: number | null
  availability: string
  lastSeenAt?: string | null
  priceDrop?: number | null
  distanceKm?: number | null
}

export interface HistoryPoint {
  at: string
  price?: number | null
  availability?: string | null
}

export interface PriceReference {
  price: number
  source: string
  month: string
  difference: number
  differencePercent: number
  confidence: string | number
}

export interface Analysis {
  preferenceMatch?: number | null
  score?: number | null
  confidence?: string | number | null
  positives?: string[]
  cautions?: string[]
  reference?: PriceReference | null
  market?: {
    count: number
    median?: number | null
    min?: number | null
    max?: number | null
    typicalMileage?: number | null
    trend?: number | null
    isOutlier?: boolean
  } | null
}

export interface ListingDetail extends Listing {
  manufactureYear?: number | null
  engine?: string | null
  fuel?: string | null
  transmission?: string | null
  bodyType?: string | null
  power?: string | number | null
  color?: string | null
  equipment?: string[]
  description?: string | null
  images?: string[]
  seller?: string | null
  originalUrl?: string | null
  publishedAt?: string | null
  firstSeenAt?: string | null
  history: HistoryPoint[]
  analysis?: Analysis | null
  similar: Listing[]
}

export interface Summary {
  active: number
  total: number
  reductions: number
  sources: number
  featured: Listing[]
  recentDrops: Listing[]
}

export interface ListingPage {
  items: Listing[]
  total: number
  page: number
  pageSize: number
}

export interface Session { email: string; isAdmin: boolean }
export interface SavedSearch { id: string; name: string; query: string; notify: boolean; isInterestProfile: boolean }
export interface Alert { id: string; message: string; createdAt: string; read: boolean; listingId?: string | null }
export interface SourceOption { id: string; name: string }
export interface CollectionSource extends SourceOption {
  provider: string
  endpoint?: string | null
  configurationJson: string
  isEnabled: boolean
  isDemo: boolean
  intervalMinutes: number
  timeoutSeconds: number
  maxConcurrency: number
  nextRunAt?: string | null
  lastSuccessfulRunAt?: string | null
}
export interface CollectionRun {
  id: string
  sourceId: string
  sourceName: string
  status: string
  requestedAt: string
  startedAt?: string | null
  completedAt?: string | null
  safeError?: string | null
  newCount: number
  updatedCount: number
  observedCount: number
  unavailableCount: number
}
export interface DuplicateCandidate {
  id: string
  listingId: string
  otherListingId: string
  title: string
  otherTitle: string
  confidence: number
  reason: string
  status: string
}

export const availableSources = queryOptions({
  queryKey: ['sources'],
  queryFn: ({ signal }) => api<SourceOption[]>('/api/sources', { signal }),
})
export const listingResults = (params: string) => queryOptions({
  queryKey: ['listings', params],
  queryFn: ({ signal }) => api<ListingPage>('/api/listings' + (params ? '?' + params : ''), { signal }),
})

export const summary = queryOptions({ queryKey: ['summary'], queryFn: ({ signal }) => api<Summary>('/api/summary', { signal }) })
export const listing = (id: string, profileId = '') => queryOptions({
  queryKey: ['listing', id, profileId],
  queryFn: ({ signal }) => api<ListingDetail>('/api/listings/' + encodeURIComponent(id)
    + (profileId ? '?profileId=' + encodeURIComponent(profileId) : ''), { signal }),
  retry: (count, error) => (!(error instanceof ApiError) || error.status >= 500) && count < 1,
})
export const session = queryOptions({
  queryKey: ['session'],
  async queryFn({ signal }) {
    try { return await api<Session>('/api/me', { signal }) }
    catch (error) {
      if (error instanceof ApiError && error.status === 401) return null
      throw error
    }
  },
})
export const favorites = queryOptions({
  queryKey: ['user', 'favorites'],
  queryFn: ({ signal }) => api<Listing[]>('/api/me/favorites', { signal }),
})
export const searches = queryOptions({
  queryKey: ['user', 'searches'],
  queryFn: ({ signal }) => api<SavedSearch[]>('/api/me/searches', { signal }),
})
export const alerts = queryOptions({
  queryKey: ['user', 'alerts'],
  queryFn: ({ signal }) => api<Alert[]>('/api/me/alerts', { signal }),
})
export const useSession = () => useQuery(session)

const moneyFormat = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL', maximumFractionDigits: 0 })
const amountFormat = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 1 })
const dateFormat = new Intl.DateTimeFormat('pt-BR', { dateStyle: 'short' })
export const unknown = 'Não informado'
export const money = (value?: number | null) => value == null ? unknown : moneyFormat.format(value)
export const number = (value?: number | null) => value == null ? unknown : amountFormat.format(value)
export const distance = (value?: number | null) => value == null ? unknown : number(value) + ' km'
export const date = (value?: string | null) => value && Number.isFinite(Date.parse(value)) ? dateFormat.format(new Date(value)) : unknown
const timeFormat = new Intl.DateTimeFormat('pt-BR', { dateStyle: 'short', timeStyle: 'short' })
export const dateTime = (value?: string | null) => value && Number.isFinite(Date.parse(value)) ? timeFormat.format(new Date(value)) : unknown
export const place = (record: Listing) => [record.city, record.state].filter(Boolean).join(', ') || unknown
export const title = (record: Listing) => [record.make, record.model].filter(Boolean).join(' ')
export const displayConfidence = (confidence?: string | number | null) => {
  if (typeof confidence === 'number') return number(confidence <= 1 ? confidence * 100 : confidence) + '%'
  if (!confidence) return unknown
  const labels: Record<string, string> = { low: 'Baixa', moderate: 'Moderada', medium: 'Moderada', high: 'Alta' }
  return labels[confidence.toLowerCase()] ?? confidence
}
export const statusLabel = (status?: string | null) => {
  const labels: Record<string, string> = { active: 'Ativo', unavailable: 'Indisponível', unknown: 'A verificar' }
  return labels[String(status).toLowerCase()] ?? 'A verificar'
}
export const safeUrl = (raw?: string | null, local = false) => {
  if (!raw) return undefined
  if (local && raw.startsWith('/') && !raw.startsWith('//') && !raw.includes('\\')) return raw
  try {
    const url = new URL(raw)
    if ((url.protocol === 'https:' || url.protocol === 'http:') && !url.username && !url.password) return url.href
  } catch { return undefined }
}
