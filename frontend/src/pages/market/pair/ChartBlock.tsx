import type { ReactNode } from 'react';

import type {
  BookCandle,
  ChartPoint,
  LiquidationCandle,
  LiveCandle,
  PumpEvent,
} from '@/api/market';
import { Button } from '@/shared/ui/Button';

import type { ChartBookMap, ChartWalls } from '../chartDrawing';
import type { SetItem } from '../indicators/catalog';
import { PairChart } from '../PairChart';
import type { IdeaLine, IdeaMark } from '../pairSeries';
import type { ChartHistory } from './useChartHistory';
import { bookPanelIds } from './useChartOrderBook';

/**
 * The chart of a pair with what it tells about its history (spec market-overview «График пары», «OI и фандинг под
 * графиком»): the failed or loading pages and the chart itself once the page of the instrument answered, with the panels
 * of the set of indicators; the failure of the open interest is told in its panel with «Повторить».
 */
export function ChartBlock({
  className = '',
  history,
  known,
  share,
  live,
  funding,
  indicators,
  onRemove,
  longShort,
  liquidations,
  fundingRate,
  orderBook,
  walls,
  bookMap,
  above,
  symbol,
  marks,
  lines,
  idea,
  pumps,
  timeframe,
  onPick,
}: {
  readonly className?: string;
  readonly history: ChartHistory;
  readonly known: boolean;
  readonly share: boolean;
  readonly live: LiveCandle | null;
  readonly funding: readonly ChartPoint[];
  /** The indicators on the chart in their order, those of a share only. */
  readonly indicators: readonly SetItem[];
  readonly onRemove: (key: string) => void;
  /**
   * The share of longs of the candles, that its read failed with its «Повторить», and that the pair has none — the exchange
   * tells no ratio of it (change redesign-pair-page, spec pair-long-short «Пара без доли лонгов»).
   */
  readonly longShort: {
    readonly points: readonly ChartPoint[];
    readonly error: string | null;
    readonly retry: () => void;
    readonly none: boolean;
  };
  /**
   * The liquidations of the candles and that their read failed with its «Повторить» (change redesign-pair-page, spec
   * pair-liquidations «Ликвидации по свечам»).
   */
  readonly liquidations: {
    readonly candles: readonly LiquidationCandle[];
    readonly error: string | null;
    readonly retry: () => void;
  };
  /** The predicted funding rate of the candles and that its read failed with its «Повторить» (change redesign-pair-page). */
  readonly fundingRate: {
    readonly points: readonly ChartPoint[];
    readonly error: string | null;
    readonly retry: () => void;
  };
  /**
   * The book of the candles and that its read failed with its «Повторить» (change add-pair-order-book, spec
   * pair-indicators «Панель стакана без данных»): one read for the four panels of the book.
   */
  readonly orderBook: {
    readonly candles: readonly BookCandle[];
    readonly error: string | null;
    readonly retry: () => void;
  };
  /** The walls over the candles, with the threshold and the choice of the cancelled ones (change add-pair-order-book). */
  readonly walls: ChartWalls;
  /** The map of the book behind the candles (change add-pair-order-book). */
  readonly bookMap: ChartBookMap;
  /** What stands over the chart: the row «На графике» (change add-pair-order-book). */
  readonly above?: ReactNode;
  readonly symbol: string;
  readonly marks: readonly IdeaMark[];
  readonly lines: readonly IdeaLine[];
  readonly idea: string | null;
  readonly pumps: readonly PumpEvent[] | undefined;
  readonly timeframe: string;
  readonly onPick: (id: string) => void;
}) {
  const {
    first,
    firstInterest,
    candles,
    interest,
    earlyError,
    earlyLoading,
    earlyInterestError,
    loadEarlier,
    retryInterest,
  } = history;
  const interestFailed = firstInterest.isError || earlyInterestError !== null;

  return (
    <section aria-label="График" className={`flex min-w-0 flex-col gap-3 ${className}`}>
      {above}
      {first.isError && (
        <p role="alert" className="text-err">
          Стенд не отдал свечи: {first.error.message}
        </p>
      )}
      {(first.data?.loading === true || earlyLoading) && (
        <p className="text-muted">Сервис данных догружает историю пары…</p>
      )}
      {earlyError !== null && (
        <p role="alert" aria-label="Ранние свечи" className="flex items-center gap-3 text-err">
          Стенд не отдал ранние свечи: {earlyError}
          <Button variant="ghost" size="sm" onClick={() => loadEarlier(true)}>
            Повторить
          </Button>
        </p>
      )}
      <div className="overflow-hidden rounded-[10px] border border-line">
        {known && (
          <PairChart
            share={share}
            indicators={indicators}
            onRemove={onRemove}
            panelNotes={{
              ...(interestFailed
                ? {
                    interest: {
                      text: `Стенд не отдал OI: ${firstInterest.error?.message ?? earlyInterestError ?? ''}`,
                      label: 'OI графика',
                      retry: retryInterest,
                    },
                    // The candles of open interest and their changes come by the same request (change redesign-pair-page).
                    'interest-candles': {
                      text: `Стенд не отдал OI: ${firstInterest.error?.message ?? earlyInterestError ?? ''}`,
                      label: 'OI свечами графика',
                      retry: retryInterest,
                    },
                    'interest-change': {
                      text: `Стенд не отдал OI: ${firstInterest.error?.message ?? earlyInterestError ?? ''}`,
                      label: 'Изменение OI графика',
                      retry: retryInterest,
                    },
                  }
                : {}),
              ...(fundingRate.error !== null
                ? {
                    'funding-rate': {
                      text: `Стенд не отдал ставку фандинга: ${fundingRate.error}`,
                      label: 'Ставка фандинга графика',
                      retry: fundingRate.retry,
                    },
                  }
                : {}),
              ...(longShort.error !== null
                ? {
                    longs: {
                      text: `Стенд не отдал долю лонгов: ${longShort.error}`,
                      label: 'Доля лонгов графика',
                      retry: longShort.retry,
                    },
                  }
                : longShort.none
                  ? { longs: { text: 'Биржа не сообщает долю лонгов по этой паре' } }
                  : {}),
              ...(orderBook.error !== null
                ? Object.fromEntries(
                    bookPanelIds.map((id) => [
                      id,
                      {
                        text: `Стенд не отдал стакан: ${orderBook.error}`,
                        label: 'Стакан графика',
                        retry: orderBook.retry,
                      },
                    ]),
                  )
                : {}),
              ...(liquidations.error !== null
                ? {
                    liquidations: {
                      text: `Стенд не отдал ликвидации: ${liquidations.error}`,
                      label: 'Ликвидации графика',
                      retry: liquidations.retry,
                    },
                  }
                : {}),
            }}
            longShort={longShort.points}
            liquidations={liquidations.candles}
            orderBook={orderBook.candles}
            walls={walls}
            bookMap={bookMap}
            symbol={symbol}
            fundingRate={fundingRate.points}
            candles={candles}
            live={live}
            interest={interest}
            funding={funding}
            marks={marks}
            selected={idea}
            lines={lines}
            pumps={pumps}
            timeframe={timeframe}
            onEdge={() => loadEarlier()}
            onPick={onPick}
          />
        )}
      </div>
    </section>
  );
}
