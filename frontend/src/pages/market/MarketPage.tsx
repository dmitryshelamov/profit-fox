import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { type ReactNode, useEffect } from 'react';

import { ListRefused } from '@/api/lists';
import { listMarketPairs, type MarketPair } from '@/api/market';
import { listStrategies } from '@/api/strategies';
import { FilterRow } from '@/modules/filters/FilterRow';
import { useChosenFilter } from '@/modules/filters/useChosenFilter';
import { KindChoice } from '@/modules/instrument-kind/KindChoice';
import { useInstrumentKind } from '@/modules/instrument-kind/useInstrumentKind';
import { timeframes } from '@/preview/preview';
import { Page, PageTitle } from '@/shared/ui/Page';
import { type PagedColumn, PagedTable } from '@/shared/ui/PagedTable';
import { Pager } from '@/shared/ui/Pager';
import { SelectField } from '@/shared/ui/SelectField';
import { Tabs } from '@/shared/ui/Tabs';
import { TextField } from '@/shared/ui/TextField';
import { useListSettings } from '@/shared/ui/useListSettings';
import { useNow } from '@/shared/ui/useNow';
import { useStoredState } from '@/shared/ui/useStoredState';

import { amountIn, amountText, changeText, clockText, priceIn, rateText, signTone } from './format';
import { IdeaBadges } from './IdeaBadges';
import { PumpBadge } from './PumpBadge';
import { PumpSettingsForm } from './PumpSettingsForm';

/** The tabs of «Рынок» (change add-pump-events, design.md, decision 11): the table of the pairs and the settings. */
export type MarketTab = 'pairs' | 'settings';

/** How often «Рынок» reads the snapshot again (design.md, decision 13). */
export const marketRefreshMs = 15_000;

/** A snapshot older than this is stale (spec market-overview «Снимок устарел»). */
export const staleMs = 3 * 60_000;

/** How often an open page looks at the age of the snapshot. */
const staleCheckMs = 10_000;

/** A rate of funding at or above this share, by its size, is lit. */
export const highRate = 0.0003;

const columns: readonly PagedColumn<MarketPair>[] = [
  {
    key: 'symbol',
    title: 'Пара',
    text: true,
    className: 'font-mono font-semibold',
    // A share of MOEX has the name of its company under its ticker (change add-moex-shares).
    cell: (pair) =>
      pair.share?.name ? (
        <span className="flex flex-col">
          <span>{pair.symbol}</span>
          <span className="font-sans text-[11px] font-normal text-muted">{pair.share.name}</span>
        </span>
      ) : (
        pair.symbol
      ),
  },
  {
    key: 'price',
    title: 'Цена',
    numeric: true,
    cell: (pair) => priceIn(pair.price, pair.currency),
  },
  ...(['change1h', 'change4h', 'change24h'] as const).map((key): PagedColumn<MarketPair> => ({
    key,
    title: { change1h: '1 ч', change4h: '4 ч', change24h: '24 ч' }[key],
    numeric: true,
    cell: (pair) => <span className={signTone(pair[key])}>{changeText(pair[key])}</span>,
  })),
  {
    key: 'turnover24h',
    title: 'Оборот 24 ч',
    numeric: true,
    cell: (pair) => amountIn(pair.turnover24h, pair.currency),
  },
  {
    key: 'openInterest',
    title: 'OI',
    numeric: true,
    cell: (pair) => <span className="text-muted">{amountText(pair.openInterestUsdt)}</span>,
  },
  {
    key: 'fundingRate',
    title: 'Фандинг',
    numeric: true,
    cell: (pair) => (
      <span
        className={Math.abs(Number(pair.fundingRate ?? 0)) >= highRate ? 'text-warn' : 'text-muted'}
      >
        {rateText(pair.fundingRate)}
      </span>
    ),
  },
  {
    // The last fresh event of the pump (change add-pump-events, design.md, decision 12): sorted by its moment.
    key: 'pump',
    title: 'Памп',
    cell: (pair) => <PumpBadge pump={pair.pump} price={pair.price} at={pair.updatedAt} />,
  },
  {
    key: 'ideas',
    title: 'Идеи',
    className: 'pl-10',
    cell: (pair) => <IdeaBadges ideas={pair.ideas} />,
  },
];

/** The choices above the table of «Рынок» kept in the browser; the kind of the pair is kept apart (useInstrumentKind). */
interface MarketChoices {
  readonly search: string;
  readonly strategy: string;
  readonly timeframe: string;
  readonly ideasOnly: boolean;
  /** Only the pairs with a fresh event of the pump (change add-pump-events). */
  readonly pumpsOnly: boolean;
}

const noMarketChoices: MarketChoices = {
  search: '',
  strategy: '',
  timeframe: '',
  ideasOnly: false,
  pumpsOnly: false,
};

function storedMarketChoices(stored: unknown): MarketChoices | undefined {
  if (typeof stored !== 'object' || stored === null) {
    return undefined;
  }

  const kept = stored as Record<string, unknown>;
  const text = (value: unknown) => (typeof value === 'string' ? value : '');
  return {
    search: text(kept.search),
    strategy: text(kept.strategy),
    timeframe: text(kept.timeframe),
    ideasOnly: kept.ideasOnly === true,
    pumpsOnly: kept.pumpsOnly === true,
  };
}

/**
 * «Рынок» (spec market-overview «Раздел «Рынок»»): the tab «Пары» — the snapshot of the perpetual USDT pairs a page at a
 * time, sorted by any column, with the choices above the table, a row opening the page of its pair, read again every 15
 * seconds — and the tab «Настройки» with the settings of the pump (change add-pump-events).
 */
export function MarketPage({
  tab = 'pairs',
  page,
  onTab = () => undefined,
  onPage,
}: {
  readonly tab?: MarketTab;
  readonly page: number;
  readonly onTab?: (tab: MarketTab) => void;
  readonly onPage: (page: number) => void;
}) {
  return (
    <Page>
      {tab === 'settings' ? (
        <>
          <PageTitle title="Рынок" hint="Бессрочные USDT-пары Bybit" />
          <div className="flex flex-col gap-5">
            <MarketTabs tab={tab} onTab={onTab} />
            <PumpSettingsForm />
          </div>
        </>
      ) : (
        <PairsTab page={page} onPage={onPage} tabs={<MarketTabs tab={tab} onTab={onTab} />} />
      )}
    </Page>
  );
}

function MarketTabs({
  tab,
  onTab,
}: {
  readonly tab: MarketTab;
  readonly onTab: (tab: MarketTab) => void;
}) {
  return (
    <Tabs
      label="Рынок"
      value={tab}
      className="border-b border-line"
      tabs={[
        { value: 'pairs', label: 'Пары' },
        { value: 'settings', label: 'Настройки' },
      ]}
      onChange={onTab}
    />
  );
}

/** The tab «Пары»: the table of the pairs with all its choices, as «Рынок» was before its tabs. */
function PairsTab({
  page,
  onPage,
  tabs,
}: {
  readonly page: number;
  readonly onPage: (page: number) => void;
  readonly tabs: ReactNode;
}) {
  const navigate = useNavigate();
  const list = useListSettings('market', { field: 'turnover24h', descending: true });
  // The choices above the table are kept in the browser: the page opens with what was chosen last.
  const [stored, store] = useStoredState<MarketChoices>(
    'profit-fox.choices.market',
    noMarketChoices,
    storedMarketChoices,
  );
  const { search, strategy, timeframe, ideasOnly, pumpsOnly } = stored;
  const setSearch = (value: string) => store({ ...stored, search: value });
  const setStrategy = (value: string) => store({ ...stored, strategy: value });
  const setTimeframe = (value: string) => store({ ...stored, timeframe: value });
  const setIdeasOnly = (value: boolean) => store({ ...stored, ideasOnly: value });
  const setPumpsOnly = (value: boolean) => store({ ...stored, pumpsOnly: value });
  // One kind for «Рынок» and «Идеи», kept in the browser (change add-instrument-kind-filter).
  const instrumentKind = useInstrumentKind();
  const kind = instrumentKind.kind;
  const choices = { search, strategy, timeframe, ideasOnly, pumpsOnly, kind };
  const filter = useChosenFilter('market');
  const chosen = filter.chosen ?? undefined;
  // The age of the snapshot is looked at by the clock too: a scanner that stopped sends no new answer (task 18.19).
  const now = useNow(staleCheckMs);
  const pairs = useQuery({
    queryKey: ['market', list.sort, page, list.pageSize, choices, chosen],
    queryFn: () =>
      listMarketPairs({ sort: list.sort, page, pageSize: list.pageSize, filter: chosen }, choices),
    placeholderData: keepPreviousData,
    refetchInterval: marketRefreshMs,
  });
  const strategies = useQuery({ queryKey: ['strategies'], queryFn: listStrategies });
  // A filter deleted elsewhere is dropped by the list: it is taken off here too (spec «Фильтр удалили в другой вкладке»).
  const gone = pairs.data?.filterGone === true;
  useEffect(() => {
    if (gone) {
      filter.choose(null);
    }
  }, [gone, filter]);
  const choose =
    <T,>(set: (value: T) => void) =>
    (value: T) => {
      set(value);
      onPage(1);
    };

  return (
    <>
      <PageTitle title="Рынок" hint="Бессрочные USDT-пары Bybit">
        <span className="text-[12px] text-muted">
          {pairs.data?.updatedAt != null
            ? `обновлено ${clockText(pairs.data.updatedAt)}`
            : 'снимка ещё нет'}
        </span>
      </PageTitle>
      <div className="flex flex-col gap-5">
        {tabs}
        <section aria-label="Пары рынка" className="flex flex-col gap-4">
          <div className="flex flex-wrap items-center gap-3">
            <TextField
              sign="⌕"
              aria-label="Поиск по символу"
              placeholder="Поиск по символу или названию"
              className="w-[240px]"
              value={search}
              onChange={(event) => choose(setSearch)(event.target.value)}
            />
            <KindChoice kind={kind} onChange={choose(instrumentKind.choose)} />
            <SelectField
              aria-label="Стратегия идеи"
              className="w-[200px]"
              value={strategy}
              onChange={(event) => choose(setStrategy)(event.target.value)}
            >
              <option value="">Стратегия идеи: все</option>
              {(strategies.data ?? [])
                .filter((item) => item.ideas?.enabled === true)
                .map((item) => (
                  <option key={item.name} value={item.name}>
                    {item.name}
                  </option>
                ))}
            </SelectField>
            <SelectField
              aria-label="Таймфрейм идеи"
              className="w-[140px]"
              value={timeframe}
              onChange={(event) => choose(setTimeframe)(event.target.value)}
            >
              <option value="">ТФ идеи: все</option>
              {timeframes.map((item) => (
                <option key={item} value={item}>
                  {item}
                </option>
              ))}
            </SelectField>
            <label className="flex items-center gap-2 text-[13px] text-muted">
              <input
                type="checkbox"
                className="accent-accent"
                checked={ideasOnly}
                onChange={(event) => choose(setIdeasOnly)(event.target.checked)}
              />
              Только с идеями
            </label>
            <label className="flex items-center gap-2 text-[13px] text-muted">
              <input
                type="checkbox"
                className="accent-accent"
                checked={pumpsOnly}
                onChange={(event) => choose(setPumpsOnly)(event.target.checked)}
              />
              Только пампы
            </label>
            <span className="ml-auto font-mono text-[12px] text-muted">
              {pairs.data ? `${Number(pairs.data.total)} пар` : ''}
            </span>
          </div>
          <FilterRow
            place="market"
            chosen={filter.chosen}
            onChoose={(id) => {
              filter.choose(id);
              onPage(1);
            }}
          />
          {pairs.data?.updatedAt != null && now - Number(pairs.data.updatedAt) > staleMs && (
            <p
              role="alert"
              aria-label="Снимок устарел"
              className="rounded-md border border-warn/40 bg-warn-bg px-4 py-2.5 text-warn"
            >
              Данные устарели: снимок не обновлялся с {clockText(pairs.data.updatedAt)}.
            </p>
          )}
          {pairs.error instanceof ListRefused ? (
            <p role="alert" className="text-err">
              {pairs.error.message}
            </p>
          ) : pairs.isError ? (
            <p role="alert" className="text-err">
              Стенд не отдал список пар: {pairs.error.message}
            </p>
          ) : null}
          {/* No fresh pump at all — not a page past the last one, which the pager corrects (review, task 9.5). */}
          {pairs.data && pumpsOnly && Number(pairs.data.total) === 0 ? (
            <p className="rounded-[10px] border border-line bg-panel px-6 py-10 text-center text-muted">
              Свежих пампов нет
            </p>
          ) : pairs.data ? (
            <>
              <PagedTable
                label="Пары"
                columns={columns}
                rows={pairs.data.items}
                sort={list.sort}
                rowKey={(pair) => pair.symbol}
                rowLabel={(pair) => pair.symbol}
                onSort={(sort) => {
                  list.setSort(sort);
                  onPage(1);
                }}
                onOpen={(pair) =>
                  void navigate({ to: '/market/$symbol', params: { symbol: pair.symbol } })
                }
              />
              <Pager
                total={Number(pairs.data.total)}
                page={page}
                pageSize={list.pageSize}
                onPage={onPage}
                onPageSize={(size) => {
                  list.setPageSize(size);
                  onPage(1);
                }}
              />
            </>
          ) : null}
        </section>
      </div>
    </>
  );
}
