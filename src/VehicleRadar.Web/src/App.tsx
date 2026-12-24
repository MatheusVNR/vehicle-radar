import { ArrowDownRight, ArrowRight, CarFront, ChevronDown, CircleUserRound, GitCompareArrows, Radar, Search, ShieldCheck } from 'lucide-react'
import { useQuery } from '@tanstack/react-query'
import { lazy, Suspense, useEffect, type FormEvent } from 'react'
import { Link, NavLink, Route, Routes, useLocation, useNavigate } from 'react-router-dom'
import { number, summary, useSession } from './api'
import { Account, AuthPage } from './Account'
import { Admin } from './Admin'
import { SearchPage } from './Search'
import { ComparisonProvider, EmptyState, ErrorState, Loading, ThemeButton, ThemeProvider, useComparison, VehicleList } from './ui'

const Detail = lazy(() => import('./Detail').then(module => ({ default: module.Detail })))
const Comparator = lazy(() => import('./Detail').then(module => ({ default: module.Comparator })))

function Wordmark() {
  return <Link to="/" className="wordmark" aria-label="Radar de Veículos, início">
    <span className="brand-icon"><Radar size={22} strokeWidth={2.2} aria-hidden="true" /></span>
    <span>Radar<span className="wordmark-accent"> de Veículos</span></span>
  </Link>
}

function Header() {
  const { ids } = useComparison()
  const identity = useSession()
  return <header className="site-header">
    <div className="container header-inner">
      <Wordmark />
      <nav className="primary-nav" aria-label="Navegação principal">
        <NavLink end to="/">Início</NavLink>
        <NavLink to="/busca">Buscar veículos</NavLink>
        <NavLink to="/comparar"><GitCompareArrows size={16} aria-hidden="true" /> Comparar {ids.length > 0 && <span className="counter">{ids.length}</span>}</NavLink>
      </nav>
      <div className="header-actions">
        <ThemeButton />
        {identity.data?.isAdmin && <NavLink className="icon-button" aria-label="Administração" title="Administração" to="/admin"><ShieldCheck size={20} /></NavLink>}
        <NavLink to={identity.data ? '/conta' : '/entrar'} className="button secondary compact account-link">
          <CircleUserRound size={17} aria-hidden="true" /> <span>{identity.data ? 'Minha conta' : 'Entrar'}</span>
        </NavLink>
      </div>
    </div>
  </header>
}

function CompareTray() {
  const { ids, clear } = useComparison()
  const { pathname } = useLocation()
  if (!ids.length || pathname === '/comparar') return null
  return <aside className="compare-tray" aria-label="Seleção para comparar">
    <GitCompareArrows size={21} aria-hidden="true" />
    <span>{ids.length} {ids.length === 1 ? 'veículo selecionado' : 'veículos selecionados'}</span>
    <button className="text-button" type="button" onClick={clear}>Limpar</button>
    <Link className="button primary compact" to="/comparar">Comparar <ArrowRight size={16} /></Link>
  </aside>
}

function Home() {
  const navigate = useNavigate()
  const overview = useQuery(summary)
  function search(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const term = String(new FormData(event.currentTarget).get('q') || '').trim()
    navigate(term ? '/busca?' + new URLSearchParams({ q: term }) : '/busca')
  }
  const statistics = [
    { label: 'Anúncios ativos', value: overview.data?.active, icon: CarFront },
    { label: 'Reduções de preço', value: overview.data?.reductions, icon: ArrowDownRight },
    { label: 'Fontes monitoradas', value: overview.data?.sources, icon: Radar },
  ]
  return <>
    <section className="hero">
      <div className="container">
        <div className="hero-panel">
          <div className="hero-copy">
            <span className="hero-region"><Radar size={15} aria-hidden="true" /> Maringá e região</span>
            <h1>Encontre seu próximo<br className="hero-break" /> carro com mais segurança.</h1>
            <p>Compare anúncios, consulte o histórico de preços e veja como cada oferta se posiciona no mercado.</p>
            <form className="hero-search" onSubmit={search} role="search">
              <Search size={20} aria-hidden="true" />
              <label className="sr-only" htmlFor="home-query">Marca, modelo ou versão</label>
              <input id="home-query" name="q" placeholder="Ex. Hyundai HB20, Onix Turbo" />
              <button type="submit" className="button primary">Buscar <ArrowRight size={17} aria-hidden="true" /></button>
            </form>
            <Link className="hero-advanced" to="/busca">Busca avançada <ChevronDown size={16} aria-hidden="true" /></Link>
          </div>
        </div>
        <dl className="stats-bar" aria-busy={overview.isPending}>
          {statistics.map(({ icon: Icon, label, value }) => <div key={label} className="stat">
            <span className="stat-icon"><Icon aria-hidden="true" size={21} /></span>
            <div><dt>{label}</dt><dd>{value == null ? '—' : number(value)}</dd></div>
          </div>)}
        </dl>
      </div>
    </section>
    <div className="container home-sections">
      {overview.isPending && <Loading label="Carregando ofertas em destaque…" />}
      {overview.isError && <ErrorState error={overview.error} retry={() => void overview.refetch()} />}
      {overview.data && <>
        <section aria-labelledby="featured" className="home-section">
          <div className="section-heading"><div><h2 id="featured">Ofertas em destaque</h2><p>Seleção com base na pontuação do Radar.</p></div>
            <Link className="button secondary compact" to="/busca?sort=score">Ver todas <ArrowRight size={16} /></Link>
          </div>
          {overview.data.featured.length ? <VehicleList records={overview.data.featured.slice(0, 3)} /> :
            <EmptyState heading="Sem ofertas em destaque"><Link to="/busca">Explorar anúncios</Link></EmptyState>}
        </section>
        <section aria-labelledby="reductions" className="home-section">
          <div className="section-heading"><div><h2 id="reductions">Reduções recentes</h2><p>Anúncios cujo preço baixou desde a última observação registrada.</p></div>
            <Link className="button secondary compact" to="/busca?reduced=true&sort=reduction">Ver reduções <ArrowRight size={16} /></Link>
          </div>
          {overview.data.recentDrops.length ? <VehicleList records={overview.data.recentDrops.slice(0, 3)} /> :
            <EmptyState heading="Nenhuma redução registrada">As reduções aparecem depois que o Radar observa um preço menor.</EmptyState>}
        </section>
      </>}
    </div>
  </>
}

function Site() {
  const location = useLocation()
  useEffect(() => { window.scrollTo(0, 0) }, [location.pathname])
  return <>
    <a href="#conteudo" className="skip-link">Pular para o conteúdo</a>
    <Header />
    <main id="conteudo" tabIndex={-1}>
      <Routes>
        <Route path="/" element={<Home />} />
        <Route path="/busca" element={<SearchPage />} />
        <Route path="/veiculos/:id" element={<Suspense fallback={<div className="container page"><Loading label="Carregando veÃ­culoâ€¦" /></div>}><Detail /></Suspense>} />
        <Route path="/comparar" element={<Suspense fallback={<div className="container page"><Loading label="Carregando comparaÃ§Ã£oâ€¦" /></div>}><Comparator /></Suspense>} />
        <Route path="/entrar" element={<AuthPage />} />
        <Route path="/cadastro" element={<AuthPage register />} />
        <Route path="/conta" element={<Account />} />
        <Route path="/admin" element={<Admin />} />
        <Route path="*" element={<div className="container page"><EmptyState heading="Página não encontrada"><Link to="/">Voltar para o início</Link></EmptyState></div>} />
      </Routes>
    </main>
    <footer className="site-footer"><div className="container"><Wordmark /><span>Análise de anúncios de veículos usados no Brasil.</span></div></footer>
    <CompareTray />
  </>
}

export default function App() {
  return <ThemeProvider><ComparisonProvider><Site /></ComparisonProvider></ThemeProvider>
}
