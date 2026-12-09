import {
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  redirect,
  type RouterHistory,
} from '@tanstack/react-router';

import { AppShell } from '@/app/AppShell';
import { AccountsPage } from '@/pages/accounts/AccountsPage';
import { IdeasPage } from '@/pages/ideas/IdeasPage';
import { MarketPage } from '@/pages/market/MarketPage';
import { clean, PairPage, pairSearch } from '@/pages/market/PairPage';
import { RiskPage } from '@/pages/risk/RiskPage';
import { RunFormPage } from '@/pages/runs/RunFormPage';
import { RunPage } from '@/pages/runs/RunPage';
import { RunsPage } from '@/pages/runs/RunsPage';
import { SetPage } from '@/pages/runs/SetPage';
import { ScoringPage } from '@/pages/scoring/ScoringPage';
import { NewSignalPage, SavedSignalPage } from '@/pages/signals/SignalEditorPage';
import { SignalListPage } from '@/pages/signals/SignalListPage';
import { NewStrategyPage, SavedStrategyPage } from '@/pages/strategies/StrategyEditorPage';
import { StrategyListPage } from '@/pages/strategies/StrategyListPage';
import { TradesPage } from '@/pages/trades/TradesPage';
import { pageSearch } from '@/shared/ui/useListSettings';

const rootRoute = createRootRoute({
  component: Outlet,
  notFoundComponent: () => <p className="p-6 text-muted">Такой страницы нет.</p>,
});

const indexRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/',
  beforeLoad: () => {
    throw redirect({ to: '/signals' });
  },
});

/**
 * The pages under the header: the lists, the form of a run, «Прогоны» and the pages of a run and of its set. The editors
 * stay children of the root.
 */
const shellRoute = createRoute({
  getParentRoute: () => rootRoute,
  id: 'shell',
  component: AppShell,
});

const signalsRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/signals',
  component: SignalListPage,
});

const newSignalRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/signals/new/$draftId',
  component: function NewSignalRoute() {
    const { draftId } = newSignalRoute.useParams();
    return <NewSignalPage draftId={draftId} />;
  },
});

const signalRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/signals/$name',
  component: function SignalRoute() {
    const { name } = signalRoute.useParams();
    return <SavedSignalPage name={name} />;
  },
});

const strategiesRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/strategies',
  component: StrategyListPage,
});

const newStrategyRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/strategies/new/$draftId',
  component: function NewStrategyRoute() {
    const { draftId } = newStrategyRoute.useParams();
    return <NewStrategyPage draftId={draftId} />;
  },
});

const strategyRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/strategies/$name',
  component: function StrategyRoute() {
    const { name } = strategyRoute.useParams();
    return <SavedStrategyPage name={name} />;
  },
});

/** The version a form of a run names by `?version=`; none for the latest. */
const versionSearch = (search: Record<string, unknown>): { version?: number } => {
  const version = Number(search.version);
  return Number.isInteger(version) && version > 0 ? { version } : {};
};

/** The form of a run of a strategy, under the header; `?version=` names the version, the latest without it. */
const runFormRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/strategies/$name/run',
  validateSearch: versionSearch,
  component: function RunFormRoute() {
    const { name } = runFormRoute.useParams();
    const { version } = runFormRoute.useSearch();
    return <RunFormPage name={name} version={version} />;
  },
});

/**
 * The form of a run of the strategy named `new` (task 12.8): without this route `/strategies/new/run` is the editor of a
 * new draft whose id is `run`, since a written segment ranks above a parameter.
 */
const newNamedRunFormRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/strategies/new/run',
  validateSearch: versionSearch,
  component: function NewNamedRunFormRoute() {
    const { version } = newNamedRunFormRoute.useSearch();
    return <RunFormPage name="new" version={version} />;
  },
});

const runsRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/runs',
  component: RunsPage,
});

const runRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/runs/$id',
  component: function RunRoute() {
    const { id } = runRoute.useParams();
    return <RunPage id={id} />;
  },
});

const setRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/runs/$id/sets/$n',
  component: function SetRoute() {
    const { id, n } = setRoute.useParams();
    return <SetPage id={id} number={Number(n)} />;
  },
});

/** «Идеи», under the header (change add-ideas-and-market). */
const ideasRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/ideas',
  validateSearch: (
    search: Record<string, unknown>,
  ): {
    tab?: 'journal' | 'candidates';
    page?: number;
  } => ({
    ...(search.tab === 'journal' || search.tab === 'candidates' ? { tab: search.tab } : {}),
    ...pageSearch(search),
  }),
  component: function IdeasRoute() {
    const { tab, page } = ideasRoute.useSearch();
    const navigate = ideasRoute.useNavigate();
    return (
      <IdeasPage
        tab={tab ?? 'open'}
        page={page ?? 1}
        onPlace={(next, number) =>
          void navigate({
            search: {
              ...(next === 'journal' || next === 'candidates' ? { tab: next } : {}),
              ...(number > 1 ? { page: number } : {}),
            },
          })
        }
      />
    );
  },
});

/**
 * «Рынок»: the page of the list stands in the address (spec bench-ui «Страницы списка»), and so does the tab — «Пары»
 * without a parameter, `?tab=settings` for «Настройки» (change add-pump-events, design.md, decision 11).
 */
const marketRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/market',
  validateSearch: (search: Record<string, unknown>): { tab?: 'settings'; page?: number } => ({
    ...(search.tab === 'settings' ? { tab: 'settings' as const } : {}),
    ...pageSearch(search),
  }),
  component: function MarketRoute() {
    const { tab, page } = marketRoute.useSearch();
    const navigate = marketRoute.useNavigate();
    return (
      <MarketPage
        tab={tab ?? 'pairs'}
        page={page ?? 1}
        // A visit to «Настройки» keeps the page of the table (review of add-pump-events, task 9.3).
        onTab={(next) =>
          void navigate({
            search: {
              ...(next === 'settings' ? { tab: next } : {}),
              ...(page !== undefined && page > 1 ? { page } : {}),
            },
          })
        }
        onPage={(next) => void navigate({ search: next > 1 ? { page: next } : {} })}
      />
    );
  },
});

/** The page of a pair, under the header with «Рынок» current. */
const pairRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/market/$symbol',
  validateSearch: pairSearch,
  component: function PairRoute() {
    const { symbol } = pairRoute.useParams();
    const search = pairRoute.useSearch();
    const navigate = pairRoute.useNavigate();
    return (
      <PairPage
        symbol={symbol}
        timeframe={search.timeframe ?? '1h'}
        idea={search.idea}
        page={search.page}
        tab={search.tab}
        onSearch={(change, options) =>
          void navigate({
            search: (old) => clean({ ...old, ...change }),
            replace: options?.replace ?? false,
          })
        }
      />
    );
  },
});

/** «Скоринг», under the header (change add-idea-score, design.md, decision 4). */
const scoringRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/scoring',
  component: ScoringPage,
});

/** «Аккаунты», under the header (change add-exchange-accounts, design.md, decision 9). */
const accountsRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/accounts',
  component: AccountsPage,
});

/** «Сделки», under the header (change take-idea-trades, design.md, decision 14). */
const tradesRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/trades',
  validateSearch: (
    search: Record<string, unknown>,
  ): { tab?: 'closed'; page?: number; trade?: string } => ({
    ...(search.tab === 'closed' ? { tab: 'closed' as const } : {}),
    ...pageSearch(search),
    // The window of a trade (change add-trade-window, design.md, decision 6).
    ...(typeof search.trade === 'string' && search.trade !== '' ? { trade: search.trade } : {}),
  }),
  component: function TradesRoute() {
    const { tab, page, trade } = tradesRoute.useSearch();
    const navigate = tradesRoute.useNavigate();
    return (
      <TradesPage
        tab={tab ?? 'open'}
        page={page ?? 1}
        trade={trade ?? null}
        onTrade={(id) =>
          // Opening is a new entry of the history, so «Назад» from the chart brings the window back; closing replaces it.
          void navigate({
            search: (previous) => ({
              ...(previous.tab === undefined ? {} : { tab: previous.tab }),
              ...(previous.page === undefined ? {} : { page: previous.page }),
              ...(id === null ? {} : { trade: id }),
            }),
            replace: id === null,
          })
        }
        onPlace={(next, number) =>
          void navigate({
            search: {
              ...(next === 'closed' ? { tab: 'closed' as const } : {}),
              ...(number > 1 ? { page: number } : {}),
            },
          })
        }
      />
    );
  },
});

/**
 * «Риск», under the header: the state of the risk module and all its parameters, a tab for each exchange; `?exchange=tinvest`
 * opens the tab of T-Invest (change take-moex-idea-trades, design.md, decision 12).
 */
const riskRoute = createRoute({
  getParentRoute: () => shellRoute,
  path: '/risk',
  validateSearch: (search: Record<string, unknown>): { exchange?: 'tinvest' } =>
    search.exchange === 'tinvest' ? { exchange: 'tinvest' as const } : {},
  component: function RiskRoute() {
    const { exchange } = riskRoute.useSearch();
    const navigate = riskRoute.useNavigate();
    return (
      <RiskPage
        exchange={exchange ?? 'bybit'}
        onExchange={(next) =>
          void navigate({ search: next === 'tinvest' ? { exchange: 'tinvest' as const } : {} })
        }
      />
    );
  },
});

const routeTree = rootRoute.addChildren([
  indexRoute,
  shellRoute.addChildren([
    signalsRoute,
    strategiesRoute,
    runFormRoute,
    newNamedRunFormRoute,
    runsRoute,
    runRoute,
    setRoute,
    ideasRoute,
    tradesRoute,
    riskRoute,
    marketRoute,
    pairRoute,
    scoringRoute,
    accountsRoute,
  ]),
  newSignalRoute,
  signalRoute,
  newStrategyRoute,
  strategyRoute,
]);

/** The routes of the constructor; a test passes a memory history. */
export function createAppRouter(history?: RouterHistory) {
  return createRouter({ routeTree, history, defaultPreload: false });
}

declare module '@tanstack/react-router' {
  interface Register {
    router: ReturnType<typeof createAppRouter>;
  }
}
