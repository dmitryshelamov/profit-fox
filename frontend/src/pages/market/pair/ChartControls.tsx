import { ManualEntryButtons } from '@/pages/trades/ManualEntry';
import { timeframes } from '@/preview/preview';
import { Button } from '@/shared/ui/Button';
import { Segmented } from '@/shared/ui/Segmented';

import { clockText } from '../format';
import { paneLabels } from '../PairChart';
import type { LiveState } from '../useLiveCandle';

/**
 * The row over the chart of a pair (spec pair-page-layout «Строка управления графиком»): the state of the live candle on
 * the left; on the right the entry by hand of a pair of Bybit, «Индикаторы» with the number of the indicators on, and the
 * timeframe. A share out of its main session (change add-moex-shares, spec «Живая свеча акции») tells that the trading is
 * closed, not that the update stopped.
 *
 * Until the catalog of indicators (task 2.7) the chart draws its fixed panels — four under the candles of a pair, the
 * volume under those of a share — and the button counts them; it opens nothing yet.
 */
export function ChartControls({
  symbol,
  timeframe,
  known,
  share,
  closed,
  live,
  className = '',
  onTimeframe,
}: {
  readonly className?: string;
  readonly symbol: string;
  readonly timeframe: string;
  readonly known: boolean;
  readonly share: boolean;
  readonly closed: boolean;
  readonly live: LiveState;
  readonly onTimeframe: (timeframe: string) => void;
}) {
  return (
    <div
      role="toolbar"
      aria-label="Управление графиком"
      className={`flex items-center justify-between gap-6 ${className}`}
    >
      <span
        role="status"
        aria-label="Живая свеча"
        className="flex items-center gap-2 text-[12px] text-muted"
      >
        <span
          aria-hidden="true"
          className={`size-1.5 rounded-full ${closed ? 'bg-faint' : live.state === 'live' ? 'bg-ok' : live.state === 'stopped' ? 'bg-err' : 'bg-faint'}`}
        />
        {closed
          ? 'Торги закрыты'
          : live.state === 'live' && live.candle
            ? `Живая свеча · ${clockText(live.candle.updatedAt)}`
            : live.state === 'stopped'
              ? 'Обновление остановилось · подключаемся снова'
              : 'Подключаемся к живой свече…'}
      </span>
      <span className="flex flex-1 items-center justify-end gap-6">
        {/* The entry by hand without an idea: a pair of Bybit only (change add-manual-trades, design.md, decision 6). */}
        {known && !share && <ManualEntryButtons symbol={symbol} />}
        <Button disabled>Индикаторы · {share ? 1 : paneLabels.length}</Button>
      </span>
      <Segmented
        label="Таймфрейм"
        mono
        value={timeframe}
        options={timeframes.map((item) => ({ value: item, label: item }))}
        onChange={onTimeframe}
      />
    </div>
  );
}
