import { useQueries, useQuery } from '@tanstack/react-query'
import { CategoryScale, Chart, LineController, LineElement, LinearScale, PointElement, Tooltip } from 'chart.js'
import { ArrowLeft, ArrowUpRight, BadgeCheck, CalendarDays, ExternalLink, GitCompareArrows, Info, MapPin, X } from 'lucide-react'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { Link, useParams } from 'react-router-dom'
import { date, dateTime, displayConfidence, distance, listing, money, number, place, safeUrl, searches, statusLabel, title, unknown, useSession, type HistoryPoint, type ListingDetail } from './api'
import { CompareButton, detailPath, EmptyState, ErrorState, FavoriteButton, Loading, useComparison, VehicleList, VehicleMedia } from './ui'

Chart.register(LineController, LineElement, PointElement, CategoryScale, LinearScale, Tooltip)

function PriceChart({ observations }: { observations: HistoryPoint[] }) {
  const canvas = useRef<HTMLCanvasElement>(null)
  useEffect(() => {
    if (!canvas.current) return
    const chart = new Chart(canvas.current, {
      type: 'line',
      data: {
        labels: observations.map(item => date(item.at)),
        datasets: [{
          data: observations.map(item => item.price ?? null),
          label: 'Preço anunciado',
          borderColor: '#2682ef',
          backgroundColor: '#2682ef',
          borderWidth: 2,
          tension: 0.2,
          spanGaps: false,
        }],
      },
      options: {
        responsive: true,
        maintainAspectRatio: false,
        scales: {
          x: { ticks: { maxTicksLimit: 7 } },
          y: { ticks: { maxTicksLimit: 6, callback: value => money(Number(value)) } },
        },
        plugins: {
          tooltip: { callbacks: { label: item => money(item.parsed.y) } },
        },
      },
    })
    return () => chart.destroy()
  }, [observations])
  return <div className="chart" aria-hidden="true"><canvas ref={canvas} /></div>
}

const chronology = (points: HistoryPoint[]) => [...points].sort((first, second) => Date.parse(first.at) - Date.parse(second.at))

function PriceHistory({ history }: { history: HistoryPoint[] }) {
  const observations = chronology(history)
  return <section className="panel detail-panel" aria-labelledby="history-heading">
    <h2 id="history-heading">Histórico de preços</h2>
    <p className="muted">Valores registrados nas verificações do Radar.</p>
    {observations.length > 0 ? <>
      {observations.filter(item => item.price != null).length > 1 && <PriceChart observations={observations} />}
      <details className="history-table" open={observations.length <= 2 || undefined}>
        <summary>Registros de preço ({observations.length})</summary>
        <div className="table-scroll"><table>
          <thead><tr><th scope="col">Verificação</th><th scope="col">Preço</th><th scope="col">Disponibilidade</th></tr></thead>
          <tbody>{[...observations].reverse().map((item, index) => <tr key={item.at + ':' + index}>
            <td>{dateTime(item.at)}</td><td>{money(item.price)}</td><td>{statusLabel(item.availability)}</td>
          </tr>)}</tbody>
        </table></div>
      </details>
    </> : <p>Nenhum registro de preço disponível.</p>}
  </section>
}

function Gallery({ record }: { record: ListingDetail }) {
  const images = Array.from(new Set([record.imageUrl, ...(record.images ?? [])].map(url => safeUrl(url, true))
    .filter((src): src is string => !!src)))
  const [selected, setSelected] = useState(0)
  return <section className="gallery" aria-label="Fotos do anúncio">
    <div className="gallery-main"><VehicleMedia record={record} src={images[selected]} eager /></div>
    {images.length > 1 && <div className="gallery-thumbnails">
      {images.map((src, index) => <button key={src} type="button" className="preview-button" aria-pressed={selected === index}
        aria-label={'Ver foto ' + (index + 1)} onClick={() => setSelected(index)}>
        <img src={src} alt="" loading="lazy" referrerPolicy="no-referrer" />
      </button>)}
    </div>}
  </section>
}

const hp = (value?: number | string | null) => typeof value === 'number' ? number(value) + ' cv' : value || unknown
const percent = (value?: number | null) => value == null ? unknown : number(value) + '%'
const score = (value?: number | null) => value == null ? unknown : number(value) + ' / 100'

function Facts({ rows }: { rows: [string, ReactNode][] }) {
  return <dl className="facts">{rows.map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value ?? unknown}</dd></div>)}</dl>
}

function AnalysisPanel({ record }: { record: ListingDetail }) {
  const evaluation = record.analysis
  const reference = evaluation?.reference
  const market = evaluation?.market
  return <section className="panel detail-panel" aria-labelledby="analysis-heading">
    <div className="analysis-heading"><div><h2 id="analysis-heading">Análise da oferta</h2><p className="muted">Confiança da análise · {displayConfidence(evaluation?.confidence)}</p></div>
      <span className="badge score-badge"><BadgeCheck size={17} /> {score(evaluation?.score ?? record.score)}</span>
    </div>
    <section className="analysis-subsection">
      <h3>Preço de referência</h3>
      {reference ? <Facts rows={[
        ['Valor de referência', money(reference.price)], ['Fonte', reference.source],
        ['Mês de referência', reference.month], ['Diferença', money(reference.difference) + ' (' + percent(reference.differencePercent) + ')'],
        ['Confiança da referência', displayConfidence(reference.confidence)],
      ]} /> : <p>Sem correspondência de referência para este anúncio.</p>}
    </section>
    <section className="analysis-subsection">
      <h3>Mercado comparável</h3>
      {market ? <>
        <Facts rows={[
          ['Anúncios comparáveis', market.count], ['Preço mediano', money(market.median)],
          ['Faixa observada', market.min == null || market.max == null ? unknown : money(market.min) + ' a ' + money(market.max)],
          ['Quilometragem típica', distance(market.typicalMileage)], ['Tendência observada', percent(market.trend)],
        ]} />
        {market.isOutlier && <p className="market-alert"><Info size={17} /> Preço atípico entre os anúncios comparáveis.</p>}
      </> : <p>Sem dados suficientes para comparação de mercado.</p>}
    </section>
    <div className="analysis-notes">
      <section><h3>Pontos positivos</h3>{evaluation?.positives?.length
        ? <ul>{evaluation.positives.map((item, index) => <li key={index}>{item}</li>)}</ul> : <p>Sem pontos positivos registrados.</p>}</section>
      <section><h3>Pontos de atenção</h3>{evaluation?.cautions?.length
        ? <ul>{evaluation.cautions.map((item, index) => <li key={index}>{item}</li>)}</ul> : <p>Sem pontos de atenção registrados.</p>}</section>
    </div>
  </section>
}

function DetailContent({ record }: { record: ListingDetail }) {
  const original = safeUrl(record.originalUrl)
  return <div className="container page detail-page">
    <Link className="back-link" to="/busca"><ArrowLeft size={17} /> Buscar veículos</Link>
    <div className="detail-header">
      <div>
        <div className="badge-row"><span className="badge neutral-badge">{statusLabel(record.availability)}</span>
          {record.isDemo && <span className="badge demo-badge">Demonstração</span>}</div>
        <h1>{title(record)}</h1><p>{record.version || unknown}</p>
        <div className="detail-meta"><span><MapPin size={17} />{place(record)}</span><span><CalendarDays size={17} /> Verificado em {date(record.lastSeenAt)}</span></div>
      </div>
      <div className="detail-price"><strong>{money(record.price)}</strong>
        {record.priceDrop != null && record.priceDrop > 0 && <span className="price-drop">Redução de {money(record.priceDrop)}</span>}
      </div>
    </div>
    <div className="detail-layout">
      <div className="detail-flow">
        <Gallery record={record} />
        <section className="panel detail-panel" aria-labelledby="vehicle-heading">
          <h2 id="vehicle-heading">Sobre o veículo</h2>
          <Facts rows={[
            ['Ano-modelo', record.year], ['Ano de fabricação', record.manufactureYear], ['Quilometragem', distance(record.mileage)],
            ['Motorização', record.engine], ['Potência', hp(record.power)], ['Combustível', record.fuel], ['Câmbio', record.transmission],
            ['Carroceria', record.bodyType], ['Cor', record.color],
          ]} />
          <h3>Equipamentos</h3>
          {record.equipment?.length ? <ul className="equipment-list">{record.equipment.map(item => <li key={item}>{item}</li>)}</ul> : <p>{unknown}</p>}
          <h3>Descrição do anúncio</h3>
          <p className="vehicle-description">{record.description || unknown}</p>
        </section>
        <PriceHistory history={record.history ?? []} />
      </div>
      <aside className="detail-flow">
        <section className="panel detail-panel source-panel" aria-labelledby="source-heading">
          <h2 id="source-heading">Dados do anúncio</h2>
          <Facts rows={[
            ['Fonte', record.sourceName], ['Vendedor', record.seller], ['Publicado em', date(record.publishedAt)], ['Primeira coleta', date(record.firstSeenAt)],
          ]} />
          <div className="detail-actions">
            {original && <a className="button primary" href={original} target="_blank" rel="noopener noreferrer">Ver anúncio original <ExternalLink size={16} /></a>}
            <FavoriteButton record={record} full /><CompareButton record={record} full />
          </div>
        </section>
        <AnalysisPanel record={record} />
        <PersonalFit id={record.id} />
      </aside>
    </div>
    <section className="detail-similar" aria-labelledby="similar-heading">
      <div className="section-heading"><h2 id="similar-heading">Anúncios semelhantes</h2></div>
      {record.similar?.length ? <VehicleList records={record.similar} /> :
        <EmptyState heading="Nenhum anúncio semelhante"><Link to="/busca">Ver outros veículos</Link></EmptyState>}
    </section>
  </div>
}

export function Detail() {
  const { id = '' } = useParams()
  const result = useQuery(listing(id))
  if (result.isPending) return <div className="container page"><Loading label="Carregando anúncio…" /></div>
  if (result.isError) return <div className="container page"><ErrorState error={result.error} retry={() => void result.refetch()} /></div>
  return <DetailContent key={id} record={result.data} />
}

function PersonalFit({ id }: { id: string }) {
  const identity = useSession()
  const saved = useQuery({ ...searches, enabled: !!identity.data })
  const profiles = saved.data?.filter(item => item.isInterestProfile) ?? []
  const [selected, setSelected] = useState('')
  const profile = profiles.find(item => item.id === selected)
  const match = useQuery({ ...listing(id, selected), enabled: !!identity.data && !!profile })
  if (!identity.data || profiles.length === 0) return null
  return <section className="panel detail-panel">
    <h2>Aderência ao perfil</h2>
    <label className="field"><span>Perfil de interesse</span>
      <select value={profile?.id ?? ''} onChange={event => setSelected(event.target.value)}>
        <option value="">Selecione um perfil</option>
        {profiles.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
      </select>
    </label>
    {profile && (match.isPending ? <Loading /> : match.isError ? <ErrorState error={match.error} /> :
      <p role="status">{match.data.analysis?.preferenceMatch === 100 ? 'Atende a todos os filtros do perfil.' : 'Há filtros do perfil que este anúncio não atende.'}</p>)}
  </section>
}

function RecentPrices({ points }: { points: HistoryPoint[] }) {
  if (!points.length) return unknown
  return <ul className="compact-list">{chronology(points).slice(-5).reverse().map((point, index) =>
    <li key={point.at + ':' + index}>{date(point.at)} · {money(point.price)}</li>)}</ul>
}

const low = (record: ListingDetail) => record.price
const lessMileage = (record: ListingDetail) => record.mileage
const best = (record: ListingDetail) => record.analysis?.score ?? record.score
const compareRows: Array<{
  label: string
  show: (record: ListingDetail) => ReactNode
  measure?: (record: ListingDetail) => number | null | undefined
  higher?: boolean
}> = [
  { label: 'Preço anunciado', show: record => money(record.price), measure: low },
  { label: 'Valor de referência', show: record => money(record.analysis?.reference?.price) },
  { label: 'Diferença da referência', show: record => percent(record.analysis?.reference?.differencePercent) },
  { label: 'Quilometragem', show: record => distance(record.mileage), measure: lessMileage },
  { label: 'Ano-modelo', show: record => record.year },
  { label: 'Versão', show: record => record.version },
  { label: 'Motorização', show: record => record.engine },
  { label: 'Câmbio', show: record => record.transmission },
  { label: 'Combustível', show: record => record.fuel },
  { label: 'Equipamentos', show: record => record.equipment?.length ? record.equipment.join(', ') : unknown },
  { label: 'Histórico de preços', show: record => <RecentPrices points={record.history ?? []} /> },
  { label: 'Localização', show: place },
  { label: 'Vendedor', show: record => record.seller },
  { label: 'Pontuação', show: record => score(best(record)), measure: best, higher: true },
  { label: 'Pontos positivos', show: record => record.analysis?.positives?.length ? record.analysis.positives.join(' · ') : unknown },
  { label: 'Pontos de atenção', show: record => record.analysis?.cautions?.length ? record.analysis.cautions.join(' · ') : unknown },
]

export function Comparator() {
  const { ids, toggle, clear } = useComparison()
  const results = useQueries({ queries: ids.map(id => listing(id)) })
  const records = results.flatMap(result => result.data ? [result.data] : [])
  return <div className="container page compare-page">
    <div className="page-heading split"><div><h1>Comparar veículos</h1><p>Selecione até quatro anúncios para ver preços e características lado a lado.</p></div>
      <div className="button-row"><Link className="button secondary compact" to="/busca">Buscar veículos <ArrowUpRight size={16} /></Link>
        {ids.length > 0 && <button className="button secondary compact" type="button" onClick={clear}>Limpar seleção</button>}</div>
    </div>
    {ids.length === 0 && <EmptyState heading="Nenhum veículo selecionado"><Link to="/busca">Escolher veículos para comparação</Link></EmptyState>}
    {results.some(result => result.isPending) && <Loading label="Carregando veículos para comparar…" />}
    {results.map((result, index) => result.isError && <div className="comparison-error" key={ids[index]}>
      <ErrorState error={result.error} retry={() => void result.refetch()} />
      <button className="button secondary compact" type="button" onClick={() => toggle(ids[index])}><X size={16} /> Remover anúncio</button>
    </div>)}
    {records.length > 0 && <>
      {records.length === 1 && <div className="notice"><GitCompareArrows size={20} /><p>Adicione outro veículo para ver as diferenças.</p></div>}
      <div className="panel table-scroll compare-scroll" tabIndex={0} aria-label="Tabela rolável de comparação">
        <table className="compare-table">
          <caption className="sr-only">Comparação dos veículos selecionados</caption>
          <thead><tr><th scope="col">Características</th>{records.map(record => <th scope="col" key={record.id}>
            <VehicleMedia record={record} />
            <div className="compare-column-title"><Link to={detailPath(record.id)}>{title(record)}</Link>
              <button type="button" className="icon-button" aria-label={'Remover ' + title(record) + ' da comparação'} onClick={() => toggle(record.id)}><X size={17} /></button></div>
            {record.isDemo && <span className="badge demo-badge">Demonstração</span>}
          </th>)}</tr></thead>
          <tbody>{compareRows.map(({ label, show, measure, higher }) => {
            const measurements = measure ? records.map(measure).filter((value): value is number => value != null) : []
            const highlight = new Set(measurements).size > 1 ? (higher ? Math.max(...measurements) : Math.min(...measurements)) : null
            return <tr key={label}><th scope="row">{label}</th>{records.map(record => {
              const value = show(record)
              const display = value == null || (typeof value === 'string' && !value.trim()) ? unknown : value
              return <td className={highlight !== null && measure?.(record) === highlight ? 'advantage' : ''} key={record.id}>{display}</td>
            })}</tr>
          })}</tbody>
        </table>
      </div>
    </>}
  </div>
}
