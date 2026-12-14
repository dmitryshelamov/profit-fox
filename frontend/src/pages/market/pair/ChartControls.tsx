import { ManualEntryButtons } from '@/pages/trades/ManualEntry';
import { timeframes } from '@/preview/preview';
import { Button } from '@/shared/ui/Button';
import { Menu } from '@/shared/ui/Menu';
import { Segmented } from '@/shared/ui/Segmented';

import { clockText } from '../format';
import { templates } from '../indicators/catalog';
import type { LiveState } from '../useLiveCandle';

/**
 * The row over the chart of a pair (spec pair-page-layout «Строка управления графиком»): the state of the live candle on
 * the left; on the right the entry by hand of a pair of Bybit, «Индикаторы» with the number of the indicators on, the
 * menu «Шаблон ▾» of the three templates of the catalog, applied as the catalog applies them (change redesign-pair-page,
 * mockup 41), and the timeframe. A share out of its main session (change add-moex-shares, spec «Живая свеча акции») tells that the trading is
 * closed, not that the update stopped.
 */
export function ChartControls({
  symbol,
  timeframe,
  known,
  share,
  closed,
  live,
  count,
  className = '',
  onIndicators,
  onTemplate,
  onTimeframe,
}: {
  readonly className?: string;
  readonly symbol: string;
  readonly timeframe: string;
  readonly known: boolean;
  readonly share: boolean;
  readonly closed: boolean;
  readonly live: LiveState;
  /** The number of the indicators on the chart. */
  readonly count: number;
  /** Opens the catalog of indicators. */
  readonly onIndicators: () => void;
  /** Applies the template of this id in place of the whole set. */
  readonly onTemplate: (id: string) => void;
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
        <span className="flex items-center gap-1">
          <Button onClick={onIndicators}>Индикаторы · {count}</Button>
          <Menu
            label="Шаблон"
            text="Шаблон ▾"
            menuLabel="Шаблоны"
            items={templates.map((template) => ({
              label: template.name,
              onSelect: () => onTemplate(template.id),
            }))}
          />
        </span>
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
