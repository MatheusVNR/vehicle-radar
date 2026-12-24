import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { AlertCircle, ArrowDownRight, CarFront, Gauge, GitCompareArrows, Heart, MapPin, Moon, RotateCcw, SearchX, Sun } from 'lucide-react'
import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'
import { Link, useLocation } from 'react-router-dom'
import { api, date, distance, explanation, favorites, money, place, safeUrl, title, useSession, type Listing } from './api'

export const searchPath = '/busca'
export const detailPath = (id: string) => '/veiculos/' + encodeURIComponent(id)

const comparisonKey = 'vehicle-radar:comparison'
const CompareContext = createContext<{ ids: string[]; toggle: (id: string) => void; clear: () => void } | null>(null)
const themeKey = 'vehicle-radar:theme'
const ThemeContext = createContext({ dark: false, toggle: () => {} })

export function ThemeProvider({ children }: { children: ReactNode }) {
  const [dark, setDark] = useState(() => {
    try {
      const stored = localStorage.getItem(themeKey)
      if (stored) return stored === 'dark'
    } catch { /* storage is optional */ }
    return window.matchMedia('(prefers-color-scheme: dark)').matches
  })
  useEffect(() => {
    document.documentElement.dataset.theme = dark ? 'dark' : 'light'
    document.querySelector('meta[name="theme-color"]')?.setAttribute('content', dark ? '#101724' : '#f6f8fb')
    try { localStorage.setItem(themeKey, dark ? 'dark' : 'light') } catch { /* storage is optional */ }
  }, [dark])
  return <ThemeContext.Provider value={{ dark, toggle: () => setDark(value => !value) }}>{children}</ThemeContext.Provider>
}

export function ThemeButton({ full = false }: { full?: boolean }) {
  const { dark, toggle } = useContext(ThemeContext)
  const label = dark ? 'Ativar tema claro' : 'Ativar tema escuro'
  return <button type="button" className={full ? 'button secondary compact' : 'icon-button theme-button'}
    aria-label={label} title={label} onClick={toggle}>
    {dark ? <Sun size={19} aria-hidden="true" /> : <Moon size={19} aria-hidden="true" />}
    {full && label}
  </button>
}

export function ComparisonProvider({ children }: { children: ReactNode }) {
  const [ids, setIds] = useState<string[]>(() => {
    try {
      const stored: unknown = JSON.parse(localStorage.getItem(comparisonKey) ?? '[]')
      return Array.isArray(stored) ? stored.filter(id => typeof id === 'string').slice(0, 4) : []
    } catch { return [] }
  })
  function update(next: string[]) {
    setIds(next)
    try { localStorage.setItem(comparisonKey, JSON.stringify(next)) } catch { /* storage is optional */ }
  }
  function toggle(id: string) {
    if (ids.includes(id)) update(ids.filter(item => item !== id))
    else if (ids.length < 4) update([...ids, id])
  }
  return <CompareContext.Provider value={{ ids, toggle, clear: () => update([]) }}>{children}</CompareContext.Provider>
}

export function useComparison() {
  const value = useContext(CompareContext)
  if (!value) throw new Error('ComparisonProvider is required.')
  return value
}

export function Loading({ label = 'Carregando informações…' }: { label?: string }) {
  return <div className="loading" role="status"><span className="sr-only">{label}</span><div /><div /><div /></div>
}

export function ErrorState({ error, retry }: { error: unknown; retry?: () => void }) {
  return <div className="notice error" role="alert">
    <AlertCircle aria-hidden="true" size={20} />
    <div><strong>Algo saiu do esperado</strong><p>{explanation(error)}</p></div>
    {retry && <button type="button" className="button compact secondary" onClick={retry}><RotateCcw size={15} /> Tentar novamente</button>}
  </div>
}

export function EmptyState({ heading, children }: { heading: string; children: ReactNode }) {
  return <div className="empty"><SearchX size={24} aria-hidden="true" /><h2>{heading}</h2><div>{children}</div></div>
}

export function VehicleMedia({ record, src, eager = false }: { record: Listing; src?: string | null; eager?: boolean }) {
  const url = safeUrl(src ?? record.imageUrl, true)
  const [failedUrl, setFailedUrl] = useState<string>()
  return url && url !== failedUrl
    ? <img className="vehicle-photo" src={url} alt={title(record)} loading={eager ? 'eager' : 'lazy'} referrerPolicy="no-referrer" onError={() => setFailedUrl(url)} />
    : <div className="vehicle-placeholder">
      <CarFront size={43} strokeWidth={1.25} aria-hidden="true" />
      <span>Sem foto disponível</span>
    </div>
}

export function FavoriteButton({ record, full = false }: { record: Listing; full?: boolean }) {
  const client = useQueryClient()
  const identity = useSession()
  const location = useLocation()
  const account = useQuery({ ...favorites, enabled: !!identity.data })
  const selected = account.data?.some(item => item.id === record.id) ?? false
  const label = selected ? 'Remover dos favoritos' : 'Adicionar aos favoritos'
  const mutation = useMutation({
    mutationFn: () => api<void>('/api/me/favorites/' + encodeURIComponent(record.id), { method: selected ? 'DELETE' : 'PUT' }),
    onSuccess: () => client.invalidateQueries({ queryKey: favorites.queryKey }),
  })
  const content = <><Heart size={19} aria-hidden="true" fill={selected ? 'currentColor' : 'none'} />{full && <span>{label}</span>}</>
  const className = (full ? 'button secondary' : 'icon-button favorite') + (selected ? ' selected' : '')
  if (!identity.data) {
    return <Link to="/entrar" state={{ next: location.pathname + location.search }} className={className} aria-label={label} title={label}>{content}</Link>
  }
  return <div className="favorite-action">
    <button type="button" className={className} aria-label={label} title={label} aria-pressed={selected}
      disabled={mutation.isPending || !account.isSuccess} onClick={() => mutation.mutate()}>{content}</button>
    {mutation.isError && <span className="favorite-error" role="alert">{explanation(mutation.error)}</span>}
  </div>
}

export function CompareButton({ record, full = false }: { record: Listing; full?: boolean }) {
  const { ids, toggle } = useComparison()
  const selected = ids.includes(record.id)
  const label = selected ? 'Remover da comparação' : 'Adicionar à comparação'
  const disabled = !selected && ids.length >= 4
  return <button type="button" className={(full ? 'button secondary' : 'card-compare') + (selected ? ' selected' : '')}
    aria-label={label + ' · ' + title(record)} aria-pressed={selected}
    title={disabled ? 'Limite de quatro veículos atingido' : label} disabled={disabled} onClick={() => toggle(record.id)}>
    <GitCompareArrows size={16} aria-hidden="true" />{selected ? 'Selecionado' : 'Comparar'}
  </button>
}

export function VehicleCard({ record }: { record: Listing }) {
  return <article className="vehicle-card">
    <div className="card-image">
      <Link tabIndex={-1} aria-hidden="true" to={detailPath(record.id)}><VehicleMedia record={record} /></Link>
      <div className="card-badges">
        {record.score != null && <span className="badge score-badge">{record.score} / 100</span>}
        {record.isDemo && <span className="badge demo-badge">Demonstração</span>}
      </div>
      <FavoriteButton record={record} />
    </div>
    <div className="card-content">
      <div className="card-title"><h3><Link to={detailPath(record.id)}>{title(record)}</Link></h3><p>{record.version || 'Versão não informada'}</p></div>
      <div className="vehicle-facts"><span>{record.year ?? 'Ano não informado'}</span><span><Gauge size={15} aria-hidden="true" />{distance(record.mileage)}</span></div>
      <div className="card-price"><strong>{money(record.price)}</strong>{record.priceDrop != null && record.priceDrop > 0 &&
        <span className="price-drop"><ArrowDownRight size={15} aria-hidden="true" /> {money(record.priceDrop)}</span>}</div>
      <div className="card-location"><MapPin size={15} aria-hidden="true" /><span>{place(record)}</span>
        {record.distanceKm != null && <span title="Distância em linha reta">· {distance(record.distanceKm)} em linha reta</span>}</div>
      <div className="card-footer"><div><span>{record.sourceName}</span><small>{record.lastSeenAt ? 'Verificado em ' + date(record.lastSeenAt) : 'Verificação não informada'}</small></div><CompareButton record={record} /></div>
    </div>
  </article>
}

export function VehicleList({ records, list = false }: { records: Listing[]; list?: boolean }) {
  return <div className={list ? 'vehicle-list' : 'vehicle-grid'}>{records.map(record => <VehicleCard key={record.id} record={record} />)}</div>
}
