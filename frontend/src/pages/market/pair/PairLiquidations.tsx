import type { PairLiquidations as PairLiquidationsAnswer } from '@/api/market';
import { zoneLabel } from '@/shared/time';

import { liquidationText, momentText } from '../format';
import { NoData } from './NoData';

type LiquidationWindow = PairLiquidationsAnswer['windows'][number];
type LiquidationMinute = PairLiquidationsAnswer['largest'][number];

/** The periods of the tiles of the tab, in minutes, with their captions (mockup 36). */
const periods: readonly (readonly [number, string])[] = [
  [60, 'Ликвидации за 1 ч'],
  [240, 'Ликвидации за 4 ч'],
  [720, 'Ликвидации за 12 ч'],
  [1440, 'Ликвидации за 24 ч'],
];

/** An amount of liquidations in dollars, `0` without any. */
function dollars(value: number | string): string {
  return Number(value) === 0 ? '0' : `${liquidationText(value)} $`;
}

/**
 * A tile of a period (mockup 36): the sum of the liquidations large, the longs red and the shorts green under it, a bar
 * split in their proportion, and «неполные» for minutes heard not wholly (spec pair-liquidations «Неполные минуты»).
 */
function PeriodTile({
  title,
  window,
}: {
  readonly title: string;
  readonly window: LiquidationWindow;
}) {
  const longs = Number(window.longs);
  const shorts = Number(window.shorts);
  const sum = longs + shorts;
  return (
    <div
      role="group"
      aria-label={title}
      className="flex min-w-0 flex-col gap-2 rounded-[10px] border border-line bg-panel px-4 py-3"
    >
      <div className="flex items-baseline justify-between gap-3">
        <span className="text-[11px] font-semibold text-muted">{title}</span>
        <span aria-label="Сумма" className="font-mono text-[18px] font-bold text-text">
          {dollars(sum)}
        </span>
      </div>
      <div className="flex items-baseline justify-between text-[12px]">
        <span className="text-muted">Лонги</span>
        <span aria-label="Лонги" className={`font-mono ${longs > 0 ? 'text-err' : 'text-faint'}`}>
          {dollars(longs)}
        </span>
      </div>
      <div className="flex items-baseline justify-between text-[12px]">
        <span className="text-muted">Шорты</span>
        <span aria-label="Шорты" className={`font-mono ${shorts > 0 ? 'text-ok' : 'text-faint'}`}>
          {dollars(shorts)}
        </span>
      </div>
      <span className="flex h-1 gap-0.5 overflow-hidden rounded-full bg-panel-2" aria-hidden="true">
        {sum > 0 && (
          <>
            <span
              className="h-full rounded-full bg-err"
              style={{ width: `${(longs / sum) * 100}%` }}
            />
            <span className="h-full flex-1 rounded-full bg-ok" />
          </>
        )}
      </span>
      {window.incomplete && <span className="text-[11px] text-faint">неполные</span>}
    </div>
  );
}

/** A cell of an amount of a side of a minute, with «неполные» after the larger side of a minute heard not wholly. */
function SideCell({
  value,
  tone,
  note,
}: {
  readonly value: number | string;
  readonly tone: string;
  readonly note: boolean;
}) {
  return (
    <td className={`py-1.5 text-right font-mono ${Number(value) > 0 ? tone : 'text-faint'}`}>
      {liquidationText(value)}
      {note && (
        <>
          {' '}
          <span className="font-sans text-[10px] text-faint">неполные</span>
        </>
      )}
    </td>
  );
}

/** The twenty largest minutes of the day by their sum (spec «Вкладка «Ликвидации»»), the largest first. */
function LargestMinutes({ minutes }: { readonly minutes: readonly LiquidationMinute[] }) {
  return (
    <section className="flex flex-col gap-2 rounded-[10px] border border-line bg-panel px-4 py-3.5">
      <h3 className="text-[13px] font-bold">Крупнейшие минуты за 24 ч</h3>
      {minutes.length === 0 ? (
        <p className="text-[12px] text-muted">За сутки ликвидаций не было</p>
      ) : (
        <table aria-label="Крупнейшие минуты за 24 ч" className="w-full text-[12px]">
          <thead>
            <tr className="text-left text-muted">
              <th className="py-1.5 font-normal">{`Время, ${zoneLabel()}`}</th>
              <th className="py-1.5 text-right font-normal">Лонги, $</th>
              <th className="py-1.5 text-right font-normal">Шорты, $</th>
              <th className="py-1.5 text-right font-normal">Ликвидаций</th>
            </tr>
          </thead>
          <tbody>
            {minutes.map((minute) => {
              const longsLarger = Number(minute.longs) >= Number(minute.shorts);
              return (
                <tr key={Number(minute.time)} className="border-t border-line/60">
                  <td className="py-1.5 font-mono">{momentText(minute.time)}</td>
                  <SideCell
                    value={minute.longs}
                    tone="text-err"
                    note={minute.incomplete && longsLarger}
                  />
                  <SideCell
                    value={minute.shorts}
                    tone="text-ok"
                    note={minute.incomplete && !longsLarger}
                  />
                  <td className="py-1.5 text-right font-mono">{Number(minute.count)}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
    </section>
  );
}

/**
 * The tab «Ликвидации» of a pair (change redesign-pair-page, spec pair-liquidations «Вкладка «Ликвидации»», mockup 36
 * without the map by price): the tiles of 1, 4, 12 and 24 hours with the longs, the shorts and their sum, and the twenty
 * largest minutes of the day; it says that the liquidations are known only from the start of their collection. It reads
 * the answer the header reads, renewed with it; without it — before it answers and after a failure — it has no data.
 */
export function PairLiquidations({
  liquidations,
}: {
  readonly liquidations: PairLiquidationsAnswer | undefined;
}) {
  if (liquidations === undefined) {
    return <NoData />;
  }

  if (liquidations.loading) {
    return <p className="text-[12px] text-muted">Сервис данных догружает ликвидации пары…</p>;
  }

  const windowOf = (minutes: number) =>
    liquidations.windows.find((window) => Number(window.minutes) === minutes);
  return (
    <div className="flex flex-col gap-4">
      <div className="grid grid-cols-1 gap-3 min-[640px]:grid-cols-2 min-[1200px]:grid-cols-4">
        {periods.map(([minutes, title]) => {
          const window = windowOf(minutes);
          return window === undefined ? null : (
            <PeriodTile key={minutes} title={title} window={window} />
          );
        })}
      </div>
      <LargestMinutes minutes={liquidations.largest} />
      <p className="text-[11px] text-faint">
        Ликвидации есть только с начала их сбора сервисом данных: Bybit не хранит их историю · окна
        скользят до текущей минуты · «неполные» — в окне есть минуты, которые сервис данных слышал
        не целиком
      </p>
    </div>
  );
}
