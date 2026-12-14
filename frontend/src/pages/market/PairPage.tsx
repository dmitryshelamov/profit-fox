import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useEffect, useMemo, useRef, useState } from 'react';

import { listPairIdeas } from '@/api/ideas';
import {
  getMarketPair,
  getPairIndicators,
  getPairLiquidations,
  getPairLongShort,
  getPairOrderBook,
  type MarketPair,
  type PairIndicators,
  type PairLiquidations as PairLiquidationsAnswer,
  type PairLongShort,
  pairPumps,
  pairPumpsKey,
} from '@/api/market';
import { readStored, writeStored } from '@/preview/stored';
import { Page } from '@/shared/ui/Page';
import { Tabs } from '@/shared/ui/Tabs';

import { addIndicator, removeIndicator, shownOn } from './indicators/catalog';
import { applyTemplate } from './indicators/catalog';
import { Catalog } from './indicators/IndicatorCatalog';
import { entryOf } from './indicators/registry';
import { useIndicatorSet } from './indicators/useIndicatorSet';
import { marketRefreshMs } from './MarketPage';
import { ChartBlock } from './pair/ChartBlock';
import { ChartControls } from './pair/ChartControls';
import { NoData } from './pair/NoData';
import { OnChartRow } from './pair/OnChartRow';
import { bookRefreshMs, PairBook } from './pair/PairBook';
import { PairColumn } from './pair/PairColumn';
import { PairFunding } from './pair/PairFunding';
import { PairHeader } from './pair/PairHeader';
import { PairIdeas, usePairIdeas } from './pair/PairIdeas';
import { PairLiquidations } from './pair/PairLiquidations';
import { PairSpot } from './pair/PairSpot';
import { PairWindows } from './pair/PairWindows';
import { type PairSearch, type PairTab, pairTabs } from './pair/search';
import { keptDaysOf, useChartBookMap } from './pair/useChartBookMap';
import { useChartFundingRate } from './pair/useChartFundingRate';
import { useChartHistory } from './pair/useChartHistory';
import { useChartLiquidations } from './pair/useChartLiquidations';
import { useChartLongShort } from './pair/useChartLongShort';
import { bookPanelIds, useChartOrderBook } from './pair/useChartOrderBook';
import { useChartWalls } from './pair/useChartWalls';
import { hiddenCancelledKey } from './pair/wallSegments';
import { fundingOnCandles, ideaLines, ideaMarks } from './pairSeries';
import { useLiveCandle } from './useLiveCandle';

export { untilPayment } from './pair/PairHeader';
export { clean, type PairSearch, pairSearch } from './pair/search';

/** How the page changes its address: a new entry of the history, or in place of the one shown. */
export type OnPairSearch = (change: PairSearch, options?: { readonly replace?: boolean }) => void;

/**
 * The page of a pair (spec market-overview «Страница пары», «График пары», «Живая свеча», «Идеи на графике», «OI и
 * фандинг под графиком», «Идеи пары»; spec pair-page-layout): the numbers of the pair, the chart of the timeframe of the
 * address with the live candle, the marks and lines of its ideas, and the tabs under it with the table of its ideas and
 * its windows. A pair outside the set has no page.
 */
export function PairPage({
  symbol,
  timeframe,
  idea,
  page,
  tab,
  onSearch,
}: {
  readonly symbol: string;
  readonly timeframe: string;
  readonly idea?: string;
  readonly page?: number;
  readonly tab?: PairSearch['tab'];
  readonly onSearch: OnPairSearch;
}) {
  const pair = useQuery({
    queryKey: ['market-pair', symbol],
    queryFn: () => getMarketPair(symbol),
    refetchInterval: marketRefreshMs,
  });
  const known = pair.data !== undefined || pair.isError;
  const share = pair.data?.exchange === 'tinvest';
  // A share of MOEX has «Идеи» and «Окна» only (design.md, decision 12).
  const tabs = pairTabs.filter((item) => !share || item.share);
  // The chosen idea and the tab are apart (spec «Вкладка в адресе»): an address with an idea and no tab opens «Идеи», one
  // with a tab opens that tab, the idea staying chosen on the chart.
  const shown: PairTab =
    tab !== undefined && tabs.some((item) => item.value === tab) ? tab : 'ideas';
  // The long/short ratio of the pair (change redesign-pair-page, spec pair-long-short): its tile, the row of its windows,
  // its row of the summary and the note of its panel; renewed with the header. A share has none and asks nothing.
  const longShort = useQuery({
    queryKey: ['pair-long-short', symbol],
    queryFn: () => getPairLongShort(symbol),
    enabled: pair.data !== undefined && pair.data !== null && !share,
    refetchInterval: marketRefreshMs,
  });
  // A read that failed shows nothing of before (spec pair-page-layout «Сбой одного источника»): TanStack keeps the data of
  // the last answer, and the tile, the row of the windows and the row of the summary would hold them.
  const ratio = longShort.isError ? undefined : longShort.data;
  // The liquidations of the pair (change redesign-pair-page, spec pair-liquidations): its tile, the rows of its windows, its
  // row of the summary and its tab; renewed with the header, a failure asked again at the next renewal and showing nothing
  // of before (spec pair-page-layout «Сбой одного источника»). A share has none and asks nothing.
  const liquidationsRead = useQuery({
    queryKey: ['pair-liquidations', symbol],
    queryFn: () => getPairLiquidations(symbol),
    enabled: pair.data !== undefined && pair.data !== null && !share,
    refetchInterval: marketRefreshMs,
  });
  const liquidations = liquidationsRead.isError ? undefined : liquidationsRead.data;
  // The key levels, «Индикаторы сейчас» and the place of the open interest (change redesign-pair-page, spec pair-summary):
  // counted on the server at least every 5 minutes, asked with the header so that a failure is asked again at the next
  // renewal; a failure shows nothing of before, as the ratio.
  const indicatorsRead = useQuery({
    queryKey: ['pair-indicators', symbol],
    queryFn: () => getPairIndicators(symbol),
    enabled: pair.data !== undefined && pair.data !== null,
    refetchInterval: marketRefreshMs,
  });
  const indicators = indicatorsRead.isError ? undefined : indicatorsRead.data;
  // The smallest wall chosen on «Стакан» (change add-pair-order-book, reviews of groups 1–2 and 3–7): kept here, above
  // the key of the body, so that it holds while the tab is open and the timeframe of the chart changes; it goes back to
  // the first step when another tab is open — by a click or by the address — and on another pair (design.md).
  const [stepOf, setStepOf] = useState({ symbol, step: 1 });
  const chosenStep = stepOf.symbol === symbol && shown === 'book' ? stepOf.step : 1;
  const setChosenStep = (step: number) => setStepOf({ symbol, step });
  useEffect(() => {
    if (shown !== 'book' || stepOf.symbol !== symbol) {
      setStepOf((old) => (old.step === 1 && old.symbol === symbol ? old : { symbol, step: 1 }));
    }
  }, [shown, symbol, stepOf.symbol]);
  const search = useRef(onSearch);
  search.current = onSearch;
  useEffect(() => {
    if (known && tab !== undefined && shown !== tab) {
      // A tab the page does not have — that of a pair on a share — leaves the address.
      search.current({ tab: undefined }, { replace: true });
    }
  }, [tab, known, shown]);

  if (pair.data === null) {
    return (
      <Page>
        <div className="flex flex-col items-center gap-3 rounded-[10px] border border-dashed border-line bg-panel px-6 py-16">
          <h1 className="text-base font-bold">Пары {symbol} нет</h1>
          <p className="text-muted">Такой пары нет среди торгуемых бессрочных USDT-пар Bybit.</p>
          <Link to="/market" className="text-accent hover:underline">
            ← Рынок
          </Link>
        </div>
      </Page>
    );
  }

  // Until the API says what the symbol is — a pair, a share, none — the page shows that it loads, without the tabs and the
  // layout of a pair (defect 11 of the stand): a share has other tabs and no columns of a pair.
  if (pair.data === undefined && !pair.isError) {
    return (
      <Page wide>
        <div className="flex flex-col gap-1">
          <Link to="/market" className="text-[12px] text-muted hover:text-text">
            ← Рынок
          </Link>
          <h1 className="font-mono text-[22px] font-bold">{symbol}</h1>
          <p role="status" aria-label="Пара загружается" className="text-muted">
            Загружается…
          </p>
        </div>
      </Page>
    );
  }

  // A share of MOEX (change add-moex-shares): known only once its page answered, so the chart waits for it.
  return (
    <Page wide>
      <PairHeader
        symbol={symbol}
        pair={pair.data}
        problem={pair.error?.message ?? null}
        longShort={ratio}
        liquidations={liquidations}
        interestPlace={indicators?.interestPlace}
      />
      <PairBody
        key={`${symbol}:${timeframe}:${share ? 'share' : 'pair'}`}
        known={known}
        share={share}
        pair={pair.data ?? undefined}
        longShort={ratio}
        liquidations={liquidations}
        indicatorsNow={indicators}
        tabs={tabs}
        tab={shown}
        tradingOpen={pair.data?.trading?.open !== false}
        chosenStep={chosenStep}
        onChosenStep={setChosenStep}
        symbol={symbol}
        timeframe={timeframe}
        idea={idea ?? null}
        page={page}
        onSearch={onSearch}
      />
    </Page>
  );
}

/** The most ideas the chart draws: the newest of its window. */
const chartIdeasMost = 200;

/**
 * The chart of the pair with its row of controls, and the table of its ideas: one part, since the chosen idea is drawn
 * from the ideas of the window of the chart or from the rows of the table.
 */
function PairBody({
  known,
  share,
  pair,
  longShort,
  liquidations,
  indicatorsNow,
  tabs,
  tab,
  tradingOpen,
  chosenStep,
  onChosenStep: setChosenStep,
  symbol,
  timeframe,
  idea,
  page,
  onSearch,
}: {
  /**
   * Whether the page of the instrument answered: the chart and its open interest wait for it, since a share of MOEX (change
   * add-moex-shares) has no open interest, no funding and «торги закрыты» out of its session.
   */
  readonly known: boolean;
  readonly share: boolean;
  readonly pair: MarketPair | undefined;
  /** The long/short ratio of the pair, until it answers undefined (change redesign-pair-page). */
  readonly longShort: PairLongShort | undefined;
  /** The liquidations of the pair, until they answer and after a failure undefined (change redesign-pair-page). */
  readonly liquidations: PairLiquidationsAnswer | undefined;
  /** The key levels and the indicators now of the pair, until they answer undefined (change redesign-pair-page). */
  readonly indicatorsNow: PairIndicators | undefined;
  /** The tabs of the page and the one open. */
  readonly tabs: readonly { value: PairTab; label: string }[];
  readonly tab: PairTab;
  readonly tradingOpen: boolean;
  /** The multiplier of the smallest wall chosen on «Стакан», and how it changes (change add-pair-order-book). */
  readonly chosenStep: number;
  readonly onChosenStep: (step: number) => void;
  readonly symbol: string;
  readonly timeframe: string;
  readonly idea: string | null;
  readonly page: number | undefined;
  readonly onSearch: OnPairSearch;
}) {
  const live = useLiveCandle(symbol, timeframe);
  const history = useChartHistory({ symbol, timeframe, known, share, live });
  const { candles, funding } = history;
  const ideasState = usePairIdeas({ symbol, idea, page, onSearch });
  const rows = ideasState.ideas.data?.items ?? [];
  // The chart asks the ideas of its own window, without the choices of the table (task 18.22).
  const from = candles[0] === undefined ? undefined : Number(candles[0].openTime);
  const chartIdeas = useQuery({
    queryKey: ['pair-ideas', 'chart', symbol, timeframe, from],
    queryFn: () =>
      listPairIdeas(
        symbol,
        { sort: { field: 'moment', descending: true }, page: 1, pageSize: chartIdeasMost },
        {},
        { from },
      ),
    enabled: from !== undefined,
    placeholderData: keepPreviousData,
    refetchInterval: marketRefreshMs,
  });
  const drawnIdeas = useMemo(() => chartIdeas.data?.items ?? [], [chartIdeas.data]);
  // The chosen idea is drawn alone (spec market-overview «Идеи на графике»): from the ideas of the window of the chart, or
  // from the rows of the table when it is older than the newest ideas the chart asks — the table holds its page.
  const chosen = useMemo(
    () =>
      idea === null
        ? null
        : (drawnIdeas.find((item) => item.id === idea) ??
          rows.find((item) => item.id === idea) ??
          null),
    [idea, drawnIdeas, rows],
  );
  const marks = useMemo(() => ideaMarks(chosen, timeframe), [chosen, timeframe]);
  const lines = useMemo(() => ideaLines(chosen, timeframe), [chosen, timeframe]);
  // The events of the pump of the pair (change add-pump-events, design.md, decision 12): the chart marks those of its
  // candles while no idea is chosen; a failed read leaves the chart without them.
  const pumps = useQuery({
    queryKey: pairPumpsKey(symbol),
    queryFn: () => pairPumps(symbol),
    refetchInterval: marketRefreshMs,
  });
  const fundingBars = useMemo(() => fundingOnCandles(funding, timeframe), [funding, timeframe]);
  // A share out of its main session has no live candle (change add-moex-shares, spec «Живая свеча акции»): the page tells
  // that the trading is closed, not that the update stopped; the last candle of the session stands closed.
  const closed = share && (!tradingOpen || (live.candle?.closed ?? false));
  // The set of indicators, one for every pair (spec pair-indicators «Набор помнится в браузере»): a share draws and counts
  // only those it has («Каталог акции»).
  const [set, setSet] = useIndicatorSet();
  const indicators = useMemo(() => shownOn(set, share), [set, share]);
  const [catalog, setCatalog] = useState(false);
  // The ratio of the candles of the chart, read only while its panel is on (change redesign-pair-page).
  const chartLongShort = useChartLongShort({
    symbol,
    timeframe,
    ends: history.earlierEnds,
    enabled: known && !share && indicators.some((item) => item.id === 'longs'),
  });
  // The liquidations of the candles of the chart, read only while their panel is on (change redesign-pair-page).
  const chartLiquidations = useChartLiquidations({
    symbol,
    timeframe,
    ends: history.earlierEnds,
    enabled: known && !share && indicators.some((item) => item.id === 'liquidations'),
  });
  // The predicted funding rate of the candles of the chart, read only while its panel is on (change redesign-pair-page).
  const chartFundingRate = useChartFundingRate({
    symbol,
    timeframe,
    ends: history.earlierEnds,
    enabled: known && !share && indicators.some((item) => item.id === 'funding-rate'),
  });
  // The book of the candles of the chart, read only while one of its four panels is on (change add-pair-order-book).
  const chartOrderBook = useChartOrderBook({
    symbol,
    timeframe,
    ends: history.earlierEnds,
    enabled: known && !share && indicators.some((item) => bookPanelIds.includes(item.id)),
  });
  // The book of the pair now (change add-pair-order-book, design.md, decision 5): one read for the tab and the column,
  // every 5 seconds while «Стакан» is open and every 15 seconds while it is not; the smallest wall chosen holds while the
  // tab is open. A failure shows nothing of before (spec pair-page-layout «Сбой одного источника»). A share has no book.
  const bookStep = tab === 'book' ? chosenStep : 1;
  const bookRead = useQuery({
    queryKey: ['pair-order-book', symbol, bookStep],
    queryFn: () => getPairOrderBook(symbol, bookStep),
    enabled: known && !share,
    refetchInterval: tab === 'book' ? bookRefreshMs : marketRefreshMs,
    placeholderData: keepPreviousData,
  });
  const book = bookRead.isError ? undefined : bookRead.data;
  // The walls of «Ключевые уровни» are those of the threshold (spec pair-summary «Стены в ключевых уровнях»): the read of
  // the tab serves them at the first step; while the tab shows a larger one, the first step is read on its own with the
  // header.
  const levelsRead = useQuery({
    queryKey: ['pair-order-book', symbol, 1],
    queryFn: () => getPairOrderBook(symbol, 1),
    enabled: known && !share && bookStep !== 1,
    refetchInterval: marketRefreshMs,
  });
  const levelsBook = bookStep === 1 ? book : levelsRead.isError ? undefined : levelsRead.data;
  // The walls and the map of the book on the chart (change add-pair-order-book, spec pair-indicators «Ряд «На
  // графике»»): an item of the set each, put on and off by the row over the chart and by the buttons of the tab; the
  // cancelled walls hidden or shown by a choice kept in the browser.
  const wallsOn = indicators.some((item) => item.id === 'walls');
  const mapOn = indicators.some((item) => item.id === 'book-map');
  const mapReady = entryOf('book-map')?.later === undefined;
  const togglePicture = (id: string) => {
    const on = set.find((item) => item.id === id);
    if (on !== undefined) {
      setSet(removeIndicator(set, on.key));
      return;
    }

    const added = addIndicator(set, id);
    if ('set' in added) {
      setSet(added.set);
    }
  };
  const [hideCancelled, setHideCancelled] = useState(() => readStored(hiddenCancelledKey, false));
  const chartWalls = useChartWalls({
    symbol,
    timeframe,
    ends: history.earlierEnds,
    enabled: known && !share && wallsOn,
  });
  const chartBookMap = useChartBookMap({
    symbol,
    timeframe,
    ends: history.earlierEnds,
    enabled: known && !share && mapOn,
  });
  const bookMap = useMemo(
    () => ({
      step: 0.001,
      keptDays: keptDaysOf(timeframe),
      timeframe,
      columns: chartBookMap.columns,
    }),
    // Made again with the candles too: the map says how long it is kept by the candles it is given.
    [timeframe, chartBookMap.columns, candles],
  );
  const threshold = levelsBook?.wallThreshold ?? null;
  const walls = useMemo(
    () => ({
      threshold: threshold === null ? null : Number(threshold),
      items: chartWalls.walls,
      hideCancelled,
    }),
    // Made again with the candles too: the drawing of the walls places their prices by the candles it is given.
    [threshold, chartWalls.walls, hideCancelled, candles],
  );

  return (
    <>
      {/* The chart with the column right of it, its row of controls over it (spec pair-page-layout «Части страницы пары»);
          on a screen narrower than 1200 pixels the column stands under the chart («Узкий экран»). */}
      <div className="grid grid-cols-1 gap-x-4 gap-y-3 min-[1200px]:grid-cols-[minmax(0,1fr)_300px]">
        <ChartControls
          className="min-[1200px]:col-start-1 min-[1200px]:row-start-1"
          symbol={symbol}
          timeframe={timeframe}
          known={known}
          share={share}
          closed={closed}
          live={live}
          // The pictures of the book are toggled in the row «На графике», not counted (change add-pair-order-book).
          count={indicators.filter((item) => entryOf(item.id)?.picture !== true).length}
          onIndicators={() => setCatalog(true)}
          onTemplate={(id) => setSet(applyTemplate(id))}
          onTimeframe={(next) => onSearch({ timeframe: next, page: 1 })}
        />
        <ChartBlock
          className="min-[1200px]:col-start-1 min-[1200px]:row-start-2"
          history={history}
          known={known}
          share={share}
          live={live.candle}
          funding={fundingBars}
          indicators={indicators}
          onRemove={(key) => setSet(removeIndicator(set, key))}
          longShort={{
            ...chartLongShort,
            // The exchange tells no ratio of the pair (spec pair-long-short «Пара без доли лонгов»): no last point in the
            // last day, and no point in the pages of the chart either — a feed silent for a day still has its history.
            none:
              longShort !== undefined &&
              !longShort.loading &&
              (longShort.last ?? null) === null &&
              chartLongShort.read &&
              chartLongShort.points.length === 0,
          }}
          liquidations={chartLiquidations}
          fundingRate={chartFundingRate}
          orderBook={chartOrderBook}
          walls={walls}
          bookMap={bookMap}
          symbol={symbol}
          above={
            !share && (wallsOn || mapOn) ? (
              <OnChartRow
                walls={wallsOn}
                hideCancelled={hideCancelled}
                map={mapOn}
                mapReady={mapReady}
                onWalls={() => togglePicture('walls')}
                onHideCancelled={() => {
                  writeStored(hiddenCancelledKey, !hideCancelled);
                  setHideCancelled(!hideCancelled);
                }}
                onMap={() => togglePicture('book-map')}
              />
            ) : undefined
          }
          marks={marks}
          lines={lines}
          idea={idea}
          pumps={pumps.data}
          timeframe={timeframe}
          // Only the chosen idea has marks: a click on one takes the choice off (task 2.3).
          onPick={(id) => onSearch({ idea: id === idea ? undefined : id, page: undefined })}
        />
        <PairColumn
          pair={pair}
          longShort={longShort}
          liquidations={liquidations}
          indicators={indicatorsNow}
          book={share ? undefined : levelsBook}
          className="mt-1 min-[1200px]:col-start-2 min-[1200px]:row-start-2 min-[1200px]:mt-0"
        />
      </div>
      {catalog && (
        <Catalog set={set} share={share} onChange={setSet} onClose={() => setCatalog(false)} />
      )}
      {/* The tabs under the chart (spec pair-page-layout «Вкладки страницы пары»): a tab changes the address only, so the
          chart stays as it is. Until the page of the instrument answers they are those of a pair. */}
      <section className="flex flex-col gap-4">
        <Tabs
          label="Вкладки пары"
          className="border-b border-line"
          value={tab}
          tabs={tabs.map((item) => ({
            value: item.value,
            label: item.label,
            ...(item.value === 'ideas' && ideasState.ideas.data
              ? { count: Number(ideasState.ideas.data.total) }
              : {}),
          }))}
          onChange={(next) => {
            if (next !== 'book') {
              setChosenStep(1);
            }

            onSearch({ tab: next === 'ideas' ? undefined : next });
          }}
        />
        <div role="tabpanel" aria-label={tabs.find((item) => item.value === tab)?.label}>
          {tab === 'ideas' ? (
            <PairIdeas state={ideasState} idea={idea} page={page} onSearch={onSearch} />
          ) : tab === 'windows' ? (
            pair ? (
              <PairWindows
                symbol={symbol}
                pair={pair}
                longShort={longShort}
                liquidations={liquidations}
              />
            ) : (
              // The page of the pair failed: the tab says it has no data and is asked again with the page.
              known && <NoData />
            )
          ) : tab === 'liquidations' && !share ? (
            <PairLiquidations liquidations={liquidations} />
          ) : tab === 'book' && !share ? (
            <PairBook
              pictures={{
                walls: wallsOn,
                map: mapOn,
                mapReady,
                onWalls: () => togglePicture('walls'),
                onMap: () => togglePicture('book-map'),
              }}
              symbol={symbol}
              step={bookStep}
              book={book}
              failed={bookRead.isError}
              onStep={setChosenStep}
            />
          ) : tab === 'funding' && !share ? (
            // Its requests go only while it is open (design.md, decision 11).
            <PairFunding symbol={symbol} />
          ) : tab === 'spot' && !share ? (
            // Its request goes only while it is open (design.md, decision 11).
            <PairSpot symbol={symbol} />
          ) : (
            <NoData />
          )}
        </div>
      </section>
    </>
  );
}
