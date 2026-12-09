import type { ChartPoint, LiveCandle, PumpEvent } from '@/api/market';
import { Button } from '@/shared/ui/Button';

import type { SetItem } from '../indicators/catalog';
import { PairChart } from '../PairChart';
import type { IdeaLine, IdeaMark } from '../pairSeries';
import type { ChartHistory } from './useChartHistory';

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
            interestError={
              interestFailed
                ? {
                    message: firstInterest.error?.message ?? earlyInterestError ?? '',
                    retry: retryInterest,
                  }
                : null
            }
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
