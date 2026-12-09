import type { ReactNode } from 'react';

import type { ChartPoint, LiveCandle, PumpEvent } from '@/api/market';
import { Button } from '@/shared/ui/Button';

import { amountText, rateText } from '../format';
import { PairChart } from '../PairChart';
import type { IdeaLine, IdeaMark } from '../pairSeries';
import type { ChartHistory } from './useChartHistory';

/**
 * The chart of a pair with what it tells about its history (spec market-overview «График пары», «OI и фандинг под
 * графиком»): the failed or loading pages, the chart itself once the page of the instrument answered, and under it the
 * last open interest and payment with the failure of the open interest and its «Повторить».
 */
export function ChartBlock({
  children,
  history,
  known,
  share,
  live,
  funding,
  marks,
  lines,
  idea,
  pumps,
  timeframe,
  onPick,
}: {
  readonly children?: ReactNode;
  readonly history: ChartHistory;
  readonly known: boolean;
  readonly share: boolean;
  readonly live: LiveCandle | null;
  readonly funding: readonly ChartPoint[];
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
  const lastInterest = interest.at(-1);
  const lastPayment = history.funding.at(-1);

  return (
    <section aria-label="График" className="flex flex-col gap-3">
      {children}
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
            panels={!share}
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
      {!share && (
        <div className="flex flex-wrap items-center gap-8 font-mono text-[12px] text-muted">
          <span aria-label="OI под графиком">
            OI {lastInterest ? amountText(lastInterest.value) : '—'}
          </span>
          <span aria-label="Фандинг под графиком">
            Фандинг {lastPayment ? rateText(lastPayment.value) : '—'}
          </span>
          {(firstInterest.isError || earlyInterestError !== null) && (
            <span role="alert" aria-label="OI графика" className="flex items-center gap-2 text-err">
              Стенд не отдал OI: {firstInterest.error?.message ?? earlyInterestError}
              <Button variant="ghost" size="sm" onClick={retryInterest}>
                Повторить
              </Button>
            </span>
          )}
        </div>
      )}
    </section>
  );
}
