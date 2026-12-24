import { queryOptions, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Activity, Check, Database, GitMerge, History, Play, Plus, X } from 'lucide-react'
import { useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { RequireAccount } from './Account'
import { api, availableSources, dateTime, json, number, summary, type CollectionRun, type CollectionSource, type DuplicateCandidate } from './api'
import { detailPath, EmptyState, ErrorState, Loading } from './ui'

const root = '/api/admin'
const catalog = queryOptions({
  queryKey: ['admin', 'sources'],
  queryFn: ({ signal }) => api<CollectionSource[]>(root + '/sources', { signal }),
})
const runs = queryOptions({
  queryKey: ['admin', 'runs'],
  queryFn: ({ signal }) => api<CollectionRun[]>(root + '/runs', { signal }),
})
const duplicates = queryOptions({
  queryKey: ['admin', 'duplicates'],
  queryFn: ({ signal }) => api<DuplicateCandidate[]>(root + '/duplicates', { signal }),
})
const health = queryOptions({
  queryKey: ['admin', 'health'],
  queryFn: ({ signal }) => api<{ status: string }>('/health', { signal }),
})
const providers = [
  ['file', 'Arquivo local'], ['api', 'API'], ['html', 'Página HTML'], ['javascript', 'Página com JavaScript'], ['demo', 'Demonstração'],
] as const
const runLabels: Record<string, string> = {
  pending: 'Na fila', running: 'Em andamento', succeeded: 'Concluída', partial: 'Parcial', failed: 'Falhou',
}
const duplicateLabels: Record<string, string> = { pending: 'Pendente', confirmed: 'Confirmada', rejected: 'Rejeitada' }

type SourceValues = Omit<CollectionSource, 'id' | 'nextRunAt' | 'lastSuccessfulRunAt'>

function SourceForm({ source, close }: { source?: CollectionSource; close: () => void }) {
  const client = useQueryClient()
  const [validation, setValidation] = useState('')
  const [provider, setProvider] = useState(source?.provider ?? 'file')
  const save = useMutation({
    mutationFn: (record: SourceValues) => api<CollectionSource>(root + '/sources' + (source ? '/' + encodeURIComponent(source.id) : ''),
      json(source ? 'PUT' : 'POST', record)),
    onSuccess: async () => {
      await Promise.all([
        client.invalidateQueries({ queryKey: catalog.queryKey }),
        client.invalidateQueries({ queryKey: availableSources.queryKey }),
      ])
      close()
    },
  })
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    const configurationJson = String(fields.get('configurationJson')).trim() || '{}'
    try {
      const parsed: unknown = JSON.parse(configurationJson)
      if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) throw new Error()
    } catch {
      setValidation('Insira um objeto JSON válido na configuração da fonte.')
      return
    }
    setValidation('')
    const name = String(fields.get('name')).trim()
    const endpoint = String(fields.get('endpoint') || '').trim()
    save.mutate({
      name, provider, endpoint: endpoint || null, configurationJson,
      intervalMinutes: Number(fields.get('intervalMinutes')), timeoutSeconds: Number(fields.get('timeoutSeconds')),
      maxConcurrency: Number(fields.get('maxConcurrency')), isEnabled: fields.has('isEnabled'), isDemo: fields.has('isDemo') || provider === 'demo',
    })
  }
  return <form className="panel admin-form stacked-form" onSubmit={submit}>
    <h3>{source ? 'Editar fonte' : 'Nova fonte'}</h3>
    <div className="admin-fields">
      <label className="field"><span>Nome da fonte</span><input name="name" maxLength={120} defaultValue={source?.name} required /></label>
      <label className="field"><span>Tipo de coletor</span><select name="provider" value={provider} onChange={event => setProvider(event.target.value)}>
        {providers.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select></label>
      <label className="field wide-field"><span>Endereço da fonte</span><input name="endpoint" type="url" maxLength={2000} defaultValue={source?.endpoint || ''} placeholder="https://…" /></label>
      <label className="field wide-field"><span>Configuração (JSON)</span><textarea name="configurationJson" rows={5} spellCheck={false}
        defaultValue={source?.configurationJson || '{}'} aria-describedby="configuration-help" /></label>
      <p className="field-note wide-field" id="configuration-help">{provider === 'file'
        ? 'Informe fileName com o nome do arquivo no diretório de importação.'
        : 'Para fontes remotas, informe os domínios autorizados e a referência das condições de acesso.'}</p>
      <label className="field"><span>Intervalo (minutos)</span><input name="intervalMinutes" type="number" min={1} defaultValue={source?.intervalMinutes ?? 60} required /></label>
      <label className="field"><span>Tempo limite (segundos)</span><input name="timeoutSeconds" type="number" min={1} defaultValue={source?.timeoutSeconds ?? 60} required /></label>
      <label className="field"><span>Requisições simultâneas</span><input name="maxConcurrency" type="number" min={1} defaultValue={source?.maxConcurrency ?? 1} required /></label>
    </div>
    <label className="check"><input name="isEnabled" type="checkbox" defaultChecked={source?.isEnabled ?? false} /> Fonte ativa</label>
    <label className="check"><input name="isDemo" type="checkbox" disabled={provider === 'demo'} defaultChecked={source?.isDemo ?? false} /> Dados demonstrativos</label>
    {validation && <p className="inline-error" role="alert">{validation}</p>}
    {save.isError && <ErrorState error={save.error} />}
    <div className="button-row"><button className="button primary" type="submit" disabled={save.isPending}>Salvar fonte</button>
      <button className="button secondary" type="button" onClick={close}>Cancelar</button></div>
  </form>
}

function SourceRow({ source, edit }: { source: CollectionSource; edit: () => void }) {
  const client = useQueryClient()
  const toggle = useMutation({
    mutationFn: () => api<void>(root + '/sources/' + encodeURIComponent(source.id), json('PUT', { ...source, isEnabled: !source.isEnabled })),
    onSuccess: async () => {
      await Promise.all([
        client.invalidateQueries({ queryKey: catalog.queryKey }),
        client.invalidateQueries({ queryKey: availableSources.queryKey }),
      ])
    },
  })
  const enqueue = useMutation({
    mutationFn: () => api<void>(root + '/sources/' + encodeURIComponent(source.id) + '/run', { method: 'POST' }),
    onSuccess: () => client.invalidateQueries({ queryKey: runs.queryKey }),
  })
  return <article className="panel source-row">
    <div className="source-row-header">
      <div><h3>{source.name}</h3><p>{providers.find(([value]) => value === source.provider)?.[1] ?? source.provider}</p></div>
      <div className="badge-row"><span className={'badge ' + (source.isEnabled ? 'score-badge' : 'neutral-badge')}>{source.isEnabled ? 'Ativa' : 'Inativa'}</span>
        {source.isDemo && <span className="badge demo-badge">Demonstração</span>}</div>
    </div>
    <dl className="facts">
      <div><dt>Última coleta concluída</dt><dd>{dateTime(source.lastSuccessfulRunAt)}</dd></div>
      <div><dt>Próxima coleta</dt><dd>{source.isEnabled ? dateTime(source.nextRunAt) : '—'}</dd></div>
      <div><dt>Intervalo entre coletas</dt><dd>{source.intervalMinutes} min</dd></div>
    </dl>
    {(toggle.isError || enqueue.isError) && <ErrorState error={toggle.error || enqueue.error} />}
    {enqueue.isSuccess && <p className="success-message" role="status">Coleta enfileirada. Acompanhe a execução no histórico.</p>}
    <div className="button-row">
      <button type="button" className="button primary compact" disabled={!source.isEnabled || enqueue.isPending || toggle.isPending} onClick={() => enqueue.mutate()}><Play size={16} /> Executar coleta</button>
      <button type="button" className="button secondary compact" onClick={edit}>Editar</button>
      <button type="button" className="button secondary compact" disabled={toggle.isPending || enqueue.isPending} onClick={() => toggle.mutate()}>{source.isEnabled ? 'Desativar' : 'Ativar'}</button>
    </div>
  </article>
}

function Sources() {
  const sources = useQuery({ ...catalog, refetchInterval: 10_000 })
  const [editor, setEditor] = useState<'new' | CollectionSource | null>(null)
  return <section aria-labelledby="sources-heading">
    <div className="section-heading"><div><h2 id="sources-heading">Fontes de anúncios</h2><p>Configure as fontes e acompanhe a próxima coleta.</p></div>
      <button className="button primary compact" type="button" onClick={() => setEditor('new')}><Plus size={16} /> Nova fonte</button></div>
    {editor && <SourceForm key={editor === 'new' ? editor : editor.id} source={editor === 'new' ? undefined : editor} close={() => setEditor(null)} />}
    {sources.isPending && <Loading label="Carregando fontes…" />}
    {sources.isError && <ErrorState error={sources.error} retry={() => void sources.refetch()} />}
    {sources.data?.length ? <div className="source-grid">{sources.data.map(source =>
      <SourceRow key={source.id} source={source} edit={() => setEditor(source)} />)}</div> :
      sources.isSuccess && <EmptyState heading="Nenhuma fonte cadastrada">Cadastre uma fonte para disponibilizá-la ao coletor.</EmptyState>}
  </section>
}

function Runs() {
  const history = useQuery({ ...runs, refetchInterval: 3000 })
  const [source, setSource] = useState('')
  const [status, setStatus] = useState('')
  const records = history.data?.filter(run => (!source || run.sourceId === source) && (!status || run.status.toLowerCase() === status))
  const sourceOptions = new Map(history.data?.map(run => [run.sourceId, run.sourceName]))
  return <section aria-labelledby="runs-heading">
    <div className="section-heading"><div><h2 id="runs-heading">Histórico de execuções</h2><p>Consulte os resultados e as mensagens de falha por fonte.</p></div></div>
    {history.isPending && <Loading label="Carregando execuções…" />}
    {history.isError && <ErrorState error={history.error} retry={() => void history.refetch()} />}
    {history.isSuccess && <>
      <div className="run-filters">
        <label className="field"><span>Fonte</span><select value={source} onChange={event => setSource(event.target.value)}>
          <option value="">Todas</option>{Array.from(sourceOptions, ([id, name]) => <option value={id} key={id}>{name}</option>)}
        </select></label>
        <label className="field"><span>Situação</span><select value={status} onChange={event => setStatus(event.target.value)}>
          <option value="">Todas</option>{Object.entries(runLabels).map(([value, label]) => <option value={value} key={value}>{label}</option>)}
        </select></label>
      </div>
      {records?.length ? <div className="panel table-scroll" tabIndex={0} aria-label="Tabela rolável de execuções">
        <table className="runs-table">
          <thead><tr>
            {['Fonte', 'Situação', 'Solicitada em', 'Concluída em', 'Observados', 'Novos', 'Atualizados', 'Indisponíveis', 'Log operacional'].map(label => <th scope="col" key={label}>{label}</th>)}
          </tr></thead>
          <tbody>{records.map(run => <tr key={run.id}>
            <th scope="row">{run.sourceName}</th><td><span className={'badge run-' + run.status.toLowerCase()}>{runLabels[run.status.toLowerCase()] ?? run.status}</span></td>
            <td>{dateTime(run.requestedAt)}</td><td>{dateTime(run.completedAt)}</td><td>{number(run.observedCount)}</td>
            <td>{number(run.newCount)}</td><td>{number(run.updatedCount)}</td><td>{number(run.unavailableCount)}</td><td>{run.safeError || '—'}</td>
          </tr>)}</tbody>
        </table>
      </div> : <EmptyState heading="Nenhuma execução encontrada">Verifique os filtros ou solicite uma coleta na aba Fontes.</EmptyState>}
    </>}
  </section>
}

function DuplicateRow({ record }: { record: DuplicateCandidate }) {
  const client = useQueryClient()
  const review = useMutation({
    mutationFn: (accept: boolean) => api<void>(root + '/duplicates/' + encodeURIComponent(record.id), json('PUT', { accept })),
    onSuccess: async () => {
      await Promise.all([
        client.invalidateQueries({ queryKey: duplicates.queryKey }),
        client.invalidateQueries({ queryKey: ['listings'] }),
        client.invalidateQueries({ queryKey: ['listing'] }),
        client.invalidateQueries({ queryKey: summary.queryKey }),
      ])
    },
  })
  const status = record.status.toLowerCase()
  return <article className="panel account-row">
    <div><h3><Link to={detailPath(record.listingId)}>{record.title}</Link> · <Link to={detailPath(record.otherListingId)}>{record.otherTitle}</Link></h3>
      <p>{duplicateLabels[status] ?? record.status} · Confiança {number(record.confidence <= 1 ? record.confidence * 100 : record.confidence)}%</p>
      <p>{record.reason}</p></div>
    {status === 'pending' && <div className="button-row">
      <button className="button secondary compact" type="button" disabled={review.isPending} onClick={() => review.mutate(false)}><X size={16} /> Rejeitar</button>
      <button className="button primary compact" type="button" disabled={review.isPending} onClick={() => review.mutate(true)}><Check size={16} /> Confirmar</button>
    </div>}
    {review.isError && <ErrorState error={review.error} />}
  </article>
}

function Duplicates() {
  const candidates = useQuery(duplicates)
  return <section aria-labelledby="duplicates-heading">
    <div className="section-heading"><div><h2 id="duplicates-heading">Revisão de duplicidades</h2><p>Compare os anúncios sinalizados antes de confirmar a duplicidade.</p></div></div>
    {candidates.isPending && <Loading label="Carregando duplicidades…" />}
    {candidates.isError && <ErrorState error={candidates.error} retry={() => void candidates.refetch()} />}
    {candidates.data?.length ? <div className="account-rows">{candidates.data.map(record => <DuplicateRow key={record.id} record={record} />)}</div> :
      candidates.isSuccess && <EmptyState heading="Nenhuma duplicidade registrada">Os possíveis pares serão exibidos após as coletas.</EmptyState>}
  </section>
}

function Health() {
  const state = useQuery({ ...health, refetchInterval: 15_000 })
  const status = state.data?.status.toLowerCase()
  return <section aria-labelledby="health-heading">
    <div className="section-heading"><h2 id="health-heading">Saúde do sistema</h2></div>
    {state.isPending && <Loading label="Consultando saúde da API…" />}
    {state.isError && <ErrorState error={state.error} retry={() => void state.refetch()} />}
    {status && <div className="panel account-row"><div><h3>API e banco de dados</h3><p>Verificado pelo endpoint de saúde.</p></div>
      <span className={'badge ' + (['ok', 'healthy'].includes(status) ? 'score-badge' : 'demo-badge')}>
        {['ok', 'healthy'].includes(status) ? 'Operacionais' : status}
      </span></div>}
  </section>
}

const sections = [
  { value: 'fontes', name: 'Fontes', Icon: Database, Panel: Sources },
  { value: 'execucoes', name: 'Execuções', Icon: History, Panel: Runs },
  { value: 'duplicidades', name: 'Duplicidades', Icon: GitMerge, Panel: Duplicates },
  { value: 'saude', name: 'Saúde', Icon: Activity, Panel: Health },
] as const

function Dashboard() {
  const [params, setParams] = useSearchParams()
  const { Panel, value: current } = sections.find(item => item.value === params.get('aba')) || sections[0]
  return <div className="container page admin-page">
    <div className="page-heading"><h1>Painel administrativo</h1><p>Gerencie a coleta e verifique a qualidade dos anúncios.</p></div>
    <nav className="section-nav" aria-label="Painel administrativo">
      {sections.map(({ value, name, Icon }) => <button type="button" key={value} className={value === current ? 'current' : ''}
        aria-current={value === current ? 'page' : undefined} onClick={() => setParams({ aba: value })}><Icon size={17} aria-hidden="true" /> {name}</button>)}
    </nav>
    <Panel />
  </div>
}

export function Admin() {
  return <RequireAccount admin><Dashboard /></RequireAccount>
}
