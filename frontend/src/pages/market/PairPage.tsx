import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useMemo } from 'react';

import { listPairIdeas } from '@/api/ideas';
import { getMarketPair, pairPumps, pairPumpsKey } from '@/api/market';
import { Page } from '@/shared/ui/Page';

import { marketRefreshMs } from './MarketPage';
import { ChartBlock } from './pair/ChartBlock';
import { ChartControls } from './pair/ChartControls';
import { PairHeader } from './pair/PairHeader';
import { PairIdeas, usePairIdeas } from './pair/PairIdeas';
import { PairWindows } from './pair/PairWindows';
import type { PairSearch } from './pair/search';
import { useChartHistory } from './pair/useChartHistory';
import { fundingOnCandles, ideaLines, ideaMarks } from './pairSeries';
import { useLiveCandle } from './useLiveCandle';

export { untilPayment } from './pair/PairHeader';
export { clean, type PairSearch, pairSearch } from './pair/search';

/**
 * The page of a pair (spec market-overview «Страница пары», «График пары», «Живая свеча», «Идеи на графике», «OI и
 * фандинг под графиком», «Идеи пары»): the numbers of the pair, the chart of the timeframe of the address with the live
 * candle, the marks and lines of its ideas, and the table of its ideas. A pair outside the set has no page.
 */
export function PairPage({
  symbol,
  timeframe,
  idea,
  page,
  onSearch,
}: {
  readonly symbol: string;
  readonly timeframe: string;
  readonly idea?: string;
  readonly page?: number;
  readonly onSearch: (change: PairSearch) => void;
}) {
  const pair = useQuery({
    queryKey: ['market-pair', symbol],
    queryFn: () => getMarketPair(symbol),
    refetchInterval: marketRefreshMs,
  });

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

  // A share of MOEX (change add-moex-shares): known only once its page answered, so the chart waits for it.
  const share = pair.data?.exchange === 'tinvest';
  return (
    <Page>
      <PairHeader symbol={symbol} pair={pair.data} problem={pair.error?.message ?? null} />
      {pair.data && <PairWindows symbol={symbol} pair={pair.data} />}
      <PairBody
        key={`${symbol}:${timeframe}:${share ? 'share' : 'pair'}`}
        known={pair.data !== undefined || pair.isError}
        share={share}
        tradingOpen={pair.data?.trading?.open !== false}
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
  tradingOpen,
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
  readonly tradingOpen: boolean;
  readonly symbol: string;
  readonly timeframe: string;
  readonly idea: string | null;
  readonly page: number | undefined;
  readonly onSearch: (change: PairSearch) => void;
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

  return (
    <>
      <ChartBlock
        history={history}
        known={known}
        share={share}
        live={live.candle}
        funding={fundingBars}
        marks={marks}
        lines={lines}
        idea={idea}
        pumps={pumps.data}
        timeframe={timeframe}
        // Only the chosen idea has marks: a click on one takes the choice off (task 2.3).
        onPick={(id) => onSearch({ idea: id === idea ? undefined : id, page: undefined })}
      >
        <ChartControls
          symbol={symbol}
          timeframe={timeframe}
          known={known}
          share={share}
          closed={closed}
          live={live}
          onTimeframe={(next) => onSearch({ timeframe: next, page: 1 })}
        />
      </ChartBlock>
      <PairIdeas state={ideasState} idea={idea} page={page} onSearch={onSearch} />
    </>
  );
}
