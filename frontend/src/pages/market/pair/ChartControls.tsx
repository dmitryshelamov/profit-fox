import { ManualEntryButtons } from '@/pages/trades/ManualEntry';
import { timeframes } from '@/preview/preview';
import { Segmented } from '@/shared/ui/Segmented';

import { clockText } from '../format';
import type { LiveState } from '../useLiveCandle';

/**
 * The row over the chart of a pair: the state of the live candle on the left; on the right the entry by hand of a pair of
 * Bybit and the timeframe. A share out of its main session (change add-moex-shares, spec «Живая свеча акции») tells that
 * the trading is closed, not that the update stopped.
 */
export function ChartControls({
  symbol,
  timeframe,
  known,
  share,
  closed,
  live,
  onTimeframe,
}: {
  readonly symbol: string;
  readonly timeframe: string;
  readonly known: boolean;
  readonly share: boolean;
  readonly closed: boolean;
  readonly live: LiveState;
  readonly onTimeframe: (timeframe: string) => void;
}) {
  return (
    <div className="flex items-center justify-between gap-6">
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
