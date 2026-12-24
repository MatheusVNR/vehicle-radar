import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowRight, Bell, Bookmark, CircleUserRound, Heart, LogOut, Search, Settings } from 'lucide-react'
import { useState, type FormEvent, type ReactNode } from 'react'
import { Link, Navigate, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { alerts, api, dateTime, favorites, json, searches, session, useSession, type SavedSearch } from './api'
import { detailPath, EmptyState, ErrorState, Loading, ThemeButton, VehicleList } from './ui'

const paths = { login: '/api/auth/login', register: '/api/auth/register', logout: '/api/auth/logout' }

export function RequireAccount({ children, admin = false }: { children: ReactNode; admin?: boolean }) {
  const identity = useSession()
  const location = useLocation()
  if (identity.isPending) return <div className="container page"><Loading label="Verificando sua sessão…" /></div>
  if (identity.isError) return <div className="container page"><ErrorState error={identity.error} retry={() => void identity.refetch()} /></div>
  if (!identity.data) return <Navigate to="/entrar" replace state={{ next: location.pathname + location.search }} />
  if (admin && !identity.data.isAdmin) return <div className="container page">
    <EmptyState heading="Acesso restrito">Sua conta não tem acesso à administração. <Link to="/conta">Voltar para minha conta</Link></EmptyState>
  </div>
  return children
}

export function AuthPage({ register = false }: { register?: boolean }) {
  const client = useQueryClient()
  const navigate = useNavigate()
  const location = useLocation()
  const identity = useSession()
  const next = typeof location.state?.next === 'string' && /^\/(?![/\\])/.test(location.state.next) ? location.state.next : '/conta'
  const auth = useMutation({
    mutationFn: (credentials: { email: string; password: string }) => api<void>(register ? paths.register : paths.login, json('POST', credentials)),
    onSuccess: async () => {
      client.removeQueries({ queryKey: ['user'] })
      await client.invalidateQueries({ queryKey: session.queryKey })
      navigate(next, { replace: true })
    },
  })
  if (identity.data && !auth.isPending) return <Navigate to={next} replace />

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    auth.mutate({ email: String(data.get('email')).trim(), password: String(data.get('password')) })
  }

  return <div className="container page auth-page">
    <section className="panel auth-panel">
      <span className="auth-icon"><CircleUserRound size={24} /></span>
      <h1>{register ? 'Criar conta' : 'Entrar na sua conta'}</h1>
      <p>{register ? 'Salve buscas, acompanhe anúncios e receba alertas de ofertas.' : 'Acesse seus favoritos, buscas salvas e alertas.'}</p>
      <form onSubmit={submit} className="stacked-form">
        <label className="field"><span>E-mail</span><input name="email" type="email" autoComplete="email" required maxLength={256} /></label>
        <label className="field"><span>Senha</span><input name="password" type="password" minLength={register ? 12 : 1} maxLength={128} autoComplete={register ? 'new-password' : 'current-password'} required /></label>
        {register && <p className="field-note">Use pelo menos 12 caracteres com maiúscula, minúscula, número e símbolo.</p>}
        {auth.isError && <ErrorState error={auth.error} />}
        <button type="submit" className="button primary" disabled={auth.isPending}>
          {auth.isPending ? 'Aguarde…' : register ? 'Criar conta' : 'Entrar'} <ArrowRight size={17} />
        </button>
      </form>
      <div className="auth-alt">
        {register ? 'Já tem conta?' : 'É sua primeira vez?'}{' '}
        <Link to={register ? '/entrar' : '/cadastro'} state={location.state}>{register ? 'Entrar' : 'Criar conta'}</Link>
      </div>
    </section>
  </div>
}

export function SaveSearchForm({ query, record, onCancel }: { query: string; record?: SavedSearch; onCancel: () => void }) {
  const client = useQueryClient()
  const mutation = useMutation({
    mutationFn: (values: { name: string; notify: boolean; isInterestProfile: boolean }) =>
      api<SavedSearch>(record ? '/api/me/searches/' + encodeURIComponent(record.id) : '/api/me/searches',
        json(record ? 'PUT' : 'POST', { ...values, query })),
    onSuccess: () => client.invalidateQueries({ queryKey: searches.queryKey }),
  })
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    mutation.mutate({ name: String(data.get('name')).trim(), notify: data.has('notify'), isInterestProfile: data.has('isInterestProfile') })
  }
  if (mutation.isSuccess) return <div className="notice success" role="status">
    <Bookmark size={20} aria-hidden="true" /><div><strong>Busca salva</strong><p><Link to="/conta?aba=buscas">Ver buscas e perfis</Link></p></div>
    <button className="button secondary compact" type="button" onClick={onCancel}>Fechar</button>
  </div>
  return <form className="panel save-form stacked-form" onSubmit={submit}>
    <h3>{record ? 'Editar busca salva' : 'Salvar esta busca'}</h3>
    <label className="field"><span>Nome da busca</span><input name="name" required maxLength={100} defaultValue={record?.name || ''} placeholder="Ex. Compactos até R$ 55 mil" /></label>
    <label className="check"><input name="notify" type="checkbox" defaultChecked={record?.notify ?? true} /> Receber alertas desta busca</label>
    <label className="check"><input name="isInterestProfile" type="checkbox" defaultChecked={record?.isInterestProfile || false} /> Usar como perfil de interesse</label>
    {mutation.isError && <ErrorState error={mutation.error} />}
    <div className="button-row"><button type="submit" className="button primary compact" disabled={mutation.isPending}>Salvar</button>
      <button type="button" className="button secondary compact" onClick={onCancel}>Cancelar</button></div>
  </form>
}

function SavedSearchRow({ record }: { record: SavedSearch }) {
  const [editing, setEditing] = useState(false)
  const client = useQueryClient()
  const remove = useMutation({
    mutationFn: () => api<void>('/api/me/searches/' + encodeURIComponent(record.id), { method: 'DELETE' }),
    onSuccess: () => client.invalidateQueries({ queryKey: searches.queryKey }),
  })
  const query = record.query.replace(/^\?/, '')
  if (editing) return <SaveSearchForm query={query} record={record} onCancel={() => setEditing(false)} />
  return <article className="panel account-row">
    <div><h3><Link to={'/busca' + (query ? '?' + query : '')}>{record.name}</Link></h3>
      <p>{record.isInterestProfile ? 'Perfil de interesse' : 'Busca salva'} · {record.notify ? 'Alertas ativados' : 'Alertas desativados'}</p></div>
    <div className="button-row">
      <button type="button" className="button secondary compact" onClick={() => setEditing(true)}>Editar</button>
      <button type="button" className="button secondary compact" disabled={remove.isPending} onClick={() => remove.mutate()}>Remover</button>
    </div>
    {remove.isError && <ErrorState error={remove.error} />}
  </article>
}

function SavedSearchList() {
  const saved = useQuery(searches)
  if (saved.isError) return <ErrorState error={saved.error} retry={() => void saved.refetch()} />
  if (saved.isPending) return <Loading label="Carregando buscas salvas…" />
  if (saved.data.length === 0) return <EmptyState heading="Nenhuma busca salva">
    <Link className="button primary compact" to="/busca"><Search size={16} /> Criar uma busca</Link>
  </EmptyState>
  return <div className="account-rows">{saved.data.map(record => <SavedSearchRow key={record.id} record={record} />)}</div>
}

function Followed() {
  const followed = useQuery(favorites)
  if (followed.isError) return <ErrorState error={followed.error} retry={() => void followed.refetch()} />
  if (followed.isPending) return <Loading label="Carregando favoritos…" />
  return followed.data.length > 0 ? <VehicleList records={followed.data} /> :
    <EmptyState heading="Nenhum veículo nos favoritos">Use o coração em um anúncio para acompanhar mudanças de preço. <Link to="/busca">Buscar veículos</Link></EmptyState>
}

function AlertList() {
  const client = useQueryClient()
  const inbox = useQuery({ ...alerts, refetchInterval: 15_000 })
  const read = useMutation({
    mutationFn: (id: string) => api<void>('/api/me/alerts/' + encodeURIComponent(id) + '/read', { method: 'PUT' }),
    onSuccess: () => client.invalidateQueries({ queryKey: alerts.queryKey }),
  })
  if (inbox.isError) return <ErrorState error={inbox.error} retry={() => void inbox.refetch()} />
  if (inbox.isPending) return <Loading label="Carregando notificações…" />
  if (!inbox.data.length) return <EmptyState heading="Nenhuma notificação">Ative alertas nas buscas salvas ou acompanhe veículos nos favoritos.</EmptyState>
  return <div className="account-rows">
    {read.isError && <ErrorState error={read.error} />}
    {inbox.data.map(item => <article className={'panel account-row alert-row' + (item.read ? '' : ' unread')} key={item.id}>
      <div><h3>{item.listingId ? <Link to={detailPath(item.listingId)}>{item.message}</Link> : item.message}</h3>
        <p><time dateTime={item.createdAt}>{dateTime(item.createdAt)}</time> · {item.read ? 'Lida' : 'Não lida'}</p></div>
      {!item.read && <button type="button" className="button secondary compact" disabled={read.isPending} onClick={() => read.mutate(item.id)}>Marcar como lida</button>}
    </article>)}
  </div>
}

const sections = [
  { value: 'favoritos', name: 'Favoritos', Icon: Heart },
  { value: 'buscas', name: 'Buscas e perfis', Icon: Bookmark },
  { value: 'notificacoes', name: 'Notificações', Icon: Bell },
  { value: 'preferencias', name: 'Preferências', Icon: Settings },
] as const

function Dashboard() {
  const identity = useSession()
  const client = useQueryClient()
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const section = sections.find(item => item.value === params.get('aba')) || sections[0]
  const logout = useMutation({
    mutationFn: () => api<void>(paths.logout, { method: 'POST' }),
    onSuccess: async () => {
      await client.cancelQueries({ queryKey: ['user'] })
      client.removeQueries({ queryKey: ['user'] })
      client.removeQueries({ queryKey: ['admin'] })
      client.setQueryData(session.queryKey, null)
      navigate('/', { replace: true })
    },
  })
  return <div className="container page account-page">
    <div className="page-heading split"><div><h1>Minha conta</h1><p>{identity.data?.email}</p></div>
      <button className="button secondary compact" type="button" disabled={logout.isPending} onClick={() => logout.mutate()}><LogOut size={17} /> Sair</button>
    </div>
    {logout.isError && <ErrorState error={logout.error} />}
    <nav className="section-nav" aria-label="Área da conta">
      {sections.map(({ value, name, Icon }) => <button type="button" key={value}
        className={section.value === value ? 'current' : ''}
        aria-current={section.value === value ? 'page' : undefined} onClick={() => setParams({ aba: value })}>
        <Icon size={17} aria-hidden="true" /> {name}
      </button>)}
    </nav>
    <section aria-labelledby="account-section">
      <div className="section-heading"><div><h2 id="account-section">{section.name}</h2>
        {section.value === 'favoritos' && <p>Veja os veículos que você está acompanhando.</p>}
        {section.value === 'buscas' && <p>Reabra suas buscas e gerencie os alertas dos perfis de interesse.</p>}
      </div></div>
      {section.value === 'favoritos' && <Followed />}
      {section.value === 'buscas' && <SavedSearchList />}
      {section.value === 'notificacoes' && <AlertList />}
      {section.value === 'preferencias' && <div className="panel account-row">
        <div><h3>Aparência</h3><p>Escolha o tema para este navegador.</p></div><ThemeButton full />
      </div>}
    </section>
  </div>
}

export function Account() {
  return <RequireAccount><Dashboard /></RequireAccount>
}
