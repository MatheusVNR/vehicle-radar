import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Bookmark, ChevronLeft, ChevronRight, LayoutGrid, List, LocateFixed, Search, SlidersHorizontal, X } from 'lucide-react'
import { useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { SaveSearchForm } from './Account'
import { availableSources, listingResults, number, useSession } from './api'
import { EmptyState, ErrorState, Loading, VehicleList } from './ui'

const facets = [
  ['make', 'Marca'], ['model', 'Modelo'], ['version', 'Versão'], ['engine', 'Motorização'],
  ['fuel', 'Combustível'], ['transmission', 'Câmbio'], ['bodyType', 'Carroceria'], ['color', 'Cor'],
  ['city', 'Cidade'], ['state', 'Estado'], ['equipment', 'Equipamentos'],
] as const
const ranges = [
  ['minYear', 'maxYear', 'Ano', 'Ex. 2018', 'Ex. 2024'],
  ['minPrice', 'maxPrice', 'Preço (R$)', 'Ex. 35000', 'Ex. 55000'],
  ['minMileage', 'maxMileage', 'Quilometragem (km)', 'Ex. 0', 'Ex. 80000'],
] as const
const ordering = [
  ['relevance', 'Relevância'], ['price', 'Menor preço'], ['discount', 'Maior desconto sobre a referência'],
  ['mileage', 'Menor quilometragem'], ['recent', 'Mais recentes'], ['reduction', 'Maior redução de preço'],
  ['score', 'Melhor pontuação'], ['distance', 'Distância'],
] as const
const availability = [['active', 'Ativos'], ['unavailable', 'Indisponíveis'], ['all', 'Todos']] as const
const excluded = (key: string) => 'exclude' + key[0].toUpperCase() + key.slice(1)

function Field({ name, label, type = 'text', placeholder, min }: { name: string; label: string; type?: string; placeholder?: string; min?: number }) {
  const [params] = useSearchParams()
  return <label className="field"><span>{label}</span>
    <input type={type} name={name} defaultValue={params.get(name) ?? ''} placeholder={placeholder} min={min} maxLength={type === 'text' ? 200 : undefined} />
  </label>
}

function FilterForm({ close }: { close: () => void }) {
  const [params, setParams] = useSearchParams()
  const sources = useQuery(availableSources)
  const [locationError, setLocationError] = useState('')
  const [geo, setGeo] = useState({ lat: params.get('lat') || '', lng: params.get('lng') || '' })
  const selectedSources = new Set((params.get('sourceId') ?? '').split(','))
  const excludedSources = new Set((params.get('excludeSourceId') ?? '').split(','))

  function locate() {
    setLocationError('')
    if (!navigator.geolocation) { setLocationError('A localização está indisponível neste navegador.'); return }
    navigator.geolocation.getCurrentPosition(
      ({ coords }) => setGeo({ lat: coords.latitude.toFixed(5), lng: coords.longitude.toFixed(5) }),
      () => setLocationError('Não foi possível obter sua localização. Você pode informar as coordenadas.'),
      { timeout: 8000 },
    )
  }

  function apply(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const next = new URLSearchParams()
    for (const key of ['q', 'sort', 'view']) {
      const value = params.get(key)
      if (value) next.set(key, value)
    }
    for (const [key, raw] of form) {
      const value = String(raw).trim()
      if (!value || (key === 'availability' && value === 'active')) continue
      next.set(key, next.has(key) ? next.get(key) + ',' + value : value)
    }
    if (!next.get('lat') || !next.get('lng')) {
      next.delete('lat')
      next.delete('lng')
      next.delete('radiusKm')
      if (next.get('sort') === 'distance') next.delete('sort')
    }
    if (next.get('radiusKm') && !next.has('sort')) next.set('sort', 'distance')
    setParams(next)
    close()
  }

  return <form className="filter-form" onSubmit={apply}>
    <section className="filter-group" aria-labelledby="basic-filter">
      <h3 id="basic-filter">Veículo</h3>
      <p className="field-note">Separe múltiplos valores com vírgulas.</p>
      <Field name="make" label="Marca" placeholder="Ex. Hyundai, Fiat" />
      <Field name="model" label="Modelo" placeholder="Ex. HB20, Argo" />
      <Field name="version" label="Versão" />
      {ranges.map(([min, max, label, minPlaceholder, maxPlaceholder]) => <div className="range-fields" key={min}>
        <Field name={min} label={label + ' mín.'} type="number" placeholder={minPlaceholder} min={0} />
        <Field name={max} label={label + ' máx.'} type="number" placeholder={maxPlaceholder} min={0} />
      </div>)}
    </section>
    <details className="filter-group" open={facets.slice(3).some(([key]) => params.has(key)) || undefined}>
      <summary>Características e localização</summary>
      {facets.slice(3).map(([name, label]) => <Field key={name} name={name} label={label} />)}
      <div className="geo-buttons">
        <button className="button secondary compact" type="button" onClick={locate}><LocateFixed size={16} /> Usar minha localização</button>
        <button className="text-button" type="button" onClick={() => { setGeo({ lat: '-23.4205', lng: '-51.9331' }); setLocationError('') }}>Usar centro de Maringá</button>
      </div>
      {locationError && <p className="field-note" role="status">{locationError}</p>}
      <div className="range-fields">
        <label className="field"><span>Latitude</span><input name="lat" type="number" min="-90" max="90" step="any" value={geo.lat} onChange={event => setGeo({ ...geo, lat: event.target.value })} /></label>
        <label className="field"><span>Longitude</span><input name="lng" type="number" min="-180" max="180" step="any" value={geo.lng} onChange={event => setGeo({ ...geo, lng: event.target.value })} /></label>
      </div>
      <Field name="radiusKm" label="Raio (km em linha reta)" type="number" min={1} placeholder="Ex. 100" />
    </details>
    <details className="filter-group" open={params.has('sourceId') || params.has('reduced') || params.has('belowReference') || params.has('firstSeenAfter') || params.has('availability') || undefined}>
      <summary>Oferta e fonte</summary>
      <label className="field"><span>Disponibilidade</span><select name="availability" defaultValue={params.get('availability') || 'active'}>
        {availability.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select></label>
      <Field name="firstSeenAfter" label="Primeira coleta a partir de" type="date" />
      <label className="check"><input name="reduced" type="checkbox" value="true" defaultChecked={params.get('reduced') === 'true'} /> Com redução de preço</label>
      <label className="check"><input name="belowReference" type="checkbox" value="true" defaultChecked={params.get('belowReference') === 'true'} /> Abaixo do preço de referência</label>
      {sources.data?.length ? <fieldset className="option-list"><legend>Fonte do anúncio</legend>
        {sources.data.map(source => <label className="check" key={source.id}>
          <input type="checkbox" name="sourceId" value={source.id} defaultChecked={selectedSources.has(source.id)} /> {source.name}
        </label>)}
      </fieldset> : null}
      {sources.isError && <p className="field-note">As fontes estão temporariamente indisponíveis.</p>}
      {[...selectedSources].filter(id => id && !sources.data?.some(source => source.id === id))
        .map(id => <input key={id} type="hidden" name="sourceId" value={id} />)}
    </details>
    <details className="filter-group" open={Array.from(params.keys()).some(key => key.startsWith('exclude')) || undefined}>
      <summary>Excluir características</summary>
      <p className="field-note">Separe múltiplos valores com vírgulas.</p>
      {facets.map(([name, label]) => <Field key={name} name={excluded(name)} label={'Excluir ' + label.toLowerCase()} />)}
      {sources.data?.length ? <fieldset className="option-list"><legend>Excluir fontes</legend>
        {sources.data.map(source => <label className="check" key={source.id}>
          <input type="checkbox" name="excludeSourceId" value={source.id} defaultChecked={excludedSources.has(source.id)} /> {source.name}
        </label>)}
      </fieldset> : null}
      {[...excludedSources].filter(id => id && !sources.data?.some(source => source.id === id))
        .map(id => <input key={id} type="hidden" name="excludeSourceId" value={id} />)}
    </details>
    <div className="filter-actions">
      <button type="submit" className="button primary"><SlidersHorizontal size={16} /> Aplicar filtros</button>
      <button type="button" className="text-button" onClick={() => {
        setParams(new URLSearchParams(params.get('q') ? { q: params.get('q')! } : {}))
        close()
      }}>Limpar filtros</button>
    </div>
  </form>
}

function labelFor(key: string, value: string, sources: Map<string, string>) {
  const facet = facets.find(([name]) => name === key || excluded(name) === key)
  if (facet) return (key.startsWith('exclude') ? 'Excluir ' + facet[1].toLowerCase() : facet[1]) + ' · ' + value
  const range = ranges.find(([min, max]) => key === min || key === max)
  if (range) return range[2] + (key === range[0] ? ' mín. · ' : ' máx. · ') + value
  if (key === 'sourceId' || key === 'excludeSourceId') return (key === 'sourceId' ? 'Fonte · ' : 'Excluir fonte · ') +
    value.split(',').map(item => sources.get(item) || 'Fonte selecionada').join(', ')
  if (key === 'reduced') return 'Com redução de preço'
  if (key === 'belowReference') return 'Abaixo da referência'
  if (key === 'availability') return availability.find(([name]) => name === value)?.[1] ?? value
  if (key === 'firstSeenAfter') return 'Primeira coleta · ' + value.split('-').reverse().join('/')
  if (key === 'radiusKm') return 'Até ' + value + ' km'
  if (key === 'lat' || key === 'lng') return undefined
  return undefined
}

export function SearchPage() {
  const [params, setParams] = useSearchParams()
  const [showFilters, setShowFilters] = useState(false)
  const [save, setSave] = useState(false)
  const identity = useSession()
  const sources = useQuery(availableSources)
  const request = new URLSearchParams(params)
  request.delete('view')
  request.sort()
  const results = useQuery({ ...listingResults(request.toString()), placeholderData: keepPreviousData })
  const saved = new URLSearchParams(request)
  saved.delete('page')
  saved.delete('pageSize')
  const fieldsKey = new URLSearchParams(saved)
  fieldsKey.delete('sort')
  const list = params.get('view') === 'list'
  const sourceLabels = new Map(sources.data?.map(source => [source.id, source.name]))
  const chips = [...params].flatMap(([key, value]) => {
    const label = labelFor(key, value, sourceLabels)
    return label ? [{ key, label }] : []
  })
  const pages = results.data ? Math.max(1, Math.ceil(results.data.total / results.data.pageSize)) : 1
  const page = results.data?.page || 1

  function change(key: string, value: string, resetPage = true) {
    const next = new URLSearchParams(params)
    if (value) next.set(key, value)
    else next.delete(key)
    if (resetPage) next.delete('page')
    setParams(next)
  }

  function jump(to: number) {
    change('page', to === 1 ? '' : String(to), false)
    document.getElementById('results-heading')?.focus()
  }

  return <div className="container page search-page">
    <div className="page-heading"><h1>Buscar veículos</h1><p>Filtre os anúncios e compare ofertas de acordo com o que você procura.</p></div>
    <form className="search-box" role="search" onSubmit={event => {
      event.preventDefault()
      change('q', String(new FormData(event.currentTarget).get('q') || '').trim())
    }}>
      <Search size={20} aria-hidden="true" /><label htmlFor="results-query" className="sr-only">Marca, modelo ou versão</label>
      <input key={params.get('q') || ''} id="results-query" name="q" defaultValue={params.get('q') || ''} placeholder="Marca, modelo ou versão" />
      <button className="button primary" type="submit">Buscar</button>
    </form>
    <div className="search-layout">
      <button className="button secondary mobile-filters" aria-expanded={showFilters} aria-controls="vehicle-filters" type="button" onClick={() => setShowFilters(!showFilters)}>
        <SlidersHorizontal size={17} /> Filtros {chips.length > 0 && '(' + chips.length + ')'}
      </button>
      <aside id="vehicle-filters" className={'filters panel' + (showFilters ? ' mobile-open' : '')} aria-label="Filtros de veículos">
        <div className="filter-heading"><SlidersHorizontal size={19} /><h2>Filtros</h2></div>
        <FilterForm key={fieldsKey.toString()} close={() => setShowFilters(false)} />
      </aside>
      <section className="search-results" aria-labelledby="results-heading">
        {chips.length > 0 && <div className="filter-chips" aria-label="Filtros aplicados">
          {chips.map(({ key, label }) => <button type="button" className="chip" key={key} onClick={() => change(key, '')}>
            {label}<X size={14} aria-hidden="true" /><span className="sr-only">, remover filtro</span>
          </button>)}
        </div>}
        <div className="results-bar">
          <h2 id="results-heading" tabIndex={-1} aria-live="polite">{results.data ? number(results.data.total) + (results.data.total === 1 ? ' anúncio' : ' anúncios') : 'Resultados'}</h2>
          <div className="results-controls">
            <label className="sort-control"><span className="sr-only">Ordenar por</span>
              <select value={params.get('sort') || 'relevance'} onChange={event => change('sort', event.target.value)}>
                {ordering.map(([value, label]) => <option key={value} value={value} disabled={value === 'distance' && (!params.has('lat') || !params.has('lng'))}>{label}</option>)}
              </select>
            </label>
            <div className="view-toggle" aria-label="Visualização">
              <button className="icon-button" aria-label="Ver em grade" aria-pressed={!list} type="button" onClick={() => change('view', '', false)}><LayoutGrid size={18} /></button>
              <button className="icon-button" aria-label="Ver em lista" aria-pressed={list} type="button" onClick={() => change('view', 'list', false)}><List size={18} /></button>
            </div>
            {identity.data ? <button type="button" className="button secondary compact" aria-expanded={save} onClick={() => setSave(!save)}><Bookmark size={16} /> Salvar busca</button> :
              <Link to="/entrar" className="button secondary compact" state={{ next: '/busca' + (params.size ? '?' + params : '') }}><Bookmark size={16} /> Salvar busca</Link>}
          </div>
        </div>
        {save && <SaveSearchForm query={saved.toString()} onCancel={() => setSave(false)} />}
        <div aria-busy={results.isFetching}>
          {results.isPending && <Loading label="Carregando anúncios…" />}
          {results.isError && <ErrorState error={results.error} retry={() => void results.refetch()} />}
          {results.data && (results.data.items.length > 0
            ? <VehicleList records={results.data.items} list={list} />
            : <EmptyState heading="Nenhum veículo encontrado">Altere os filtros ou tente outro termo de busca. <Link to="/busca">Limpar busca</Link></EmptyState>)}
        </div>
        {pages > 1 && <nav className="pagination" aria-label="Páginas dos resultados">
          <button className="button secondary compact" type="button" disabled={page <= 1 || results.isPlaceholderData} onClick={() => jump(page - 1)}><ChevronLeft size={17} /> Anterior</button>
          <span>Página {page} de {pages}</span>
          <button className="button secondary compact" type="button" disabled={page >= pages || results.isPlaceholderData} onClick={() => jump(page + 1)}>Próxima <ChevronRight size={17} /></button>
        </nav>}
      </section>
    </div>
  </div>
}
