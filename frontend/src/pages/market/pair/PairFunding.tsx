import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';

import {
  getPairFunding,
  getPairFundingPayments,
  type PairFunding as PairFundingAnswer,
} from '@/api/market';
import { zoneLabel } from '@/shared/time';
import { Button } from '@/shared/ui/Button';
import { useNow } from '@/shared/ui/useNow';

import { highPayment } from '../chartPanels';
import { fundingSumText, momentText } from '../format';
import { marketRefreshMs } from '../MarketPage';
import { NoData } from './NoData';
import { untilPayment } from './PairHeader';

type Period = PairFundingAnswer['periods'][number];

/** The tiles of the periods (mockup 38), by their length in days. */
const periodTitles: readonly (readonly [number, string])[] = [
  [1, 'За 24 ч'],
  [7, 'За 7 д'],
  [30, 'За 30 д'],
  [365, 'За год'],
];

/** The sizes of the positions of the table of their cost (spec «Цена удержания позиции»). */
const sizes: readonly (readonly [number, string])[] = [
  [1_000, '1 000 $'],
  [10_000, '10 000 $'],
  [100_000, '100 000 $'],
];

/** The periods of the table of the cost: 24 hours, 7 and 30 days. */
const costPeriods: readonly (readonly [number, string])[] = [
  [1, '24 ч'],
  [7, '7 д'],
  [30, '30 д'],
];

/** «3 выплаты», «1 выплата», «0 выплат». */
function paymentsWord(count: number): string {
  const tens = count % 100;
  const ones = count % 10;
  const word =
    tens >= 11 && tens <= 14
      ? 'выплат'
      : ones === 1
        ? 'выплата'
        : ones >= 2 && ones <= 4
          ? 'выплаты'
          : 'выплат';
  return `${count} ${word}`;
}

/** What a position pays or gets: `−21.00 $` red, `+21.00 $` green. */
function costText(amount: number): { readonly text: string; readonly tone: string } {
  const rounded = Math.round(amount * 100) / 100;
  if (rounded === 0) {
    return { text: '0.00 $', tone: 'text-muted' };
  }

  return rounded > 0
    ? { text: `+${rounded.toFixed(2)} $`, tone: 'text-ok' }
    : { text: `−${Math.abs(rounded).toFixed(2)} $`, tone: 'text-err' };
}

/** The rate of a year in percent with two decimals and its sign; `0.00 %` for one that rounds to zero. */
function annualText(annual: number): string {
  const percent = Number((annual * 100).toFixed(2));
  return percent === 0 ? '0.00 %' : `${percent > 0 ? '+' : ''}${percent.toFixed(2)} %`;
}

/** How often payments the service still loads are asked again, as the panels are. */
const loadingRetryMs = 5_000;

/** A tile of the tab (mockup 38): its caption, its value and quiet lines under it. */
function Tile({ title, children }: { readonly title: string; readonly children: React.ReactNode }) {
  return (
    <div
      role="group"
      aria-label={title}
      className="flex min-w-0 flex-col gap-1 rounded-[10px] border border-line bg-panel px-4 py-3"
    >
      <span className="text-[11px] font-semibold text-muted">{title}</span>
      {children}
    </div>
  );
}

/** The rate of the next payment, its step and the time to it (spec «Текущая ставка и шаг выплат»). */
function NowTile({ funding }: { readonly funding: PairFundingAnswer }) {
  const now = useNow();
  const step = funding.stepHours == null ? null : Number(funding.stepHours);
  return (
    <Tile title="Ставка сейчас">
      <span aria-label="Ставка" className="font-mono text-[18px] text-warn">
        {funding.rate == null ? '—' : fundingSumText(funding.rate)}
      </span>
      <span aria-label="Шаг" className="text-[11px] text-faint">
        {step === null ? '—' : `каждые ${Number(step.toFixed(2))} ч`}
      </span>
      <span className="text-[11px] text-faint">
        до выплаты{' '}
        <span aria-label="До выплаты" className="font-mono">
          {untilPayment(funding.nextPayment == null ? null : Number(funding.nextPayment), now)}
        </span>
      </span>
    </Tile>
  );
}

/**
 * A tile of a period (spec «Суммы выплат за периоды»): the sum of the rates and the number of payments, and over how many
 * days the sum is counted for a pair younger than the period; the tile of 30 days has the rate of a year.
 */
function PeriodTile({
  title,
  period,
  annual,
}: {
  readonly title: string;
  readonly period: Period;
  readonly annual?: number | string | null;
}) {
  const days = Number(period.days);
  const covered = Number(period.coveredDays);
  return (
    <Tile title={title}>
      <span
        aria-label="Сумма"
        className={`font-mono text-[18px] ${Number(period.sum) < 0 ? 'text-ok' : 'text-warn'}`}
      >
        {fundingSumText(period.sum)}
      </span>
      <span className="text-[11px] text-faint">
        {paymentsWord(Number(period.count))}
        {/* A pair without a single payment covers no day: no «за 0 д» (review of group 7). */}
        {/* Payments known and fewer days covered than the period: over how many days the sum is (review of the stand). */}
        {Number(period.count) > 0 &&
          covered < days &&
          (covered === 0 ? ' · меньше суток' : ` · за ${covered} д`)}
      </span>
      {annual !== undefined && (
        <span className="text-[11px] text-faint">
          годовая ставка{' '}
          <span aria-label="Годовая ставка" className="font-mono">
            {annual === null ? '—' : annualText(Number(annual))}
          </span>
        </span>
      )}
    </Tile>
  );
}

/**
 * What a position of 1 000, 10 000 and 100 000 USDT pays or gets in a long and a short over 24 hours, 7 and 30 days (spec
 * «Цена удержания позиции»): the sum of the rates times the size; a positive sum the long pays and the short gets.
 */
function CostTable({ periods }: { readonly periods: readonly Period[] }) {
  const sumOf = (days: number) =>
    Number(periods.find((period) => Number(period.days) === days)?.sum ?? 0);
  return (
    <section className="flex flex-col gap-2 rounded-[10px] border border-line bg-panel px-4 py-3.5">
      <h3 className="text-[13px] font-bold">Цена удержания позиции</h3>
      <table aria-label="Цена удержания позиции" className="w-full text-[12px]">
        <thead>
          <tr className="text-left text-muted">
            <th className="py-1.5 font-normal">Позиция</th>
            {costPeriods.flatMap(([days, name]) => [
              <th
                key={`${days}-long`}
                className="py-1.5 text-right font-normal"
              >{`${name}, лонг`}</th>,
              <th
                key={`${days}-short`}
                className="py-1.5 text-right font-normal"
              >{`${name}, шорт`}</th>,
            ])}
          </tr>
        </thead>
        <tbody>
          {sizes.map(([size, label]) => (
            <tr key={size} className="border-t border-line/60">
              <th scope="row" className="py-1.5 text-left font-normal text-muted">
                {label}
              </th>
              {costPeriods.flatMap(([days]) => {
                const long = costText(-sumOf(days) * size);
                const short = costText(sumOf(days) * size);
                return [
                  <td key={`${days}-long`} className={`py-1.5 text-right font-mono ${long.tone}`}>
                    {long.text}
                  </td>,
                  <td key={`${days}-short`} className={`py-1.5 text-right font-mono ${short.tone}`}>
                    {short.text}
                  </td>,
                ];
              })}
            </tr>
          ))}
        </tbody>
      </table>
      <p className="text-[11px] text-faint">
        По прошлым выплатам Bybit; будущие ставки будут другими
      </p>
    </section>
  );
}

/**
 * The payments of the pair, the newest first, 50 a page (spec «Таблица выплат»): a rate of 0.03 % and more by its size
 * is lit, a negative one red.
 */
function Payments({ symbol }: { readonly symbol: string }) {
  const [page, setPage] = useState(1);
  const payments = useQuery({
    queryKey: ['pair-funding-payments', symbol, page],
    queryFn: () => getPairFundingPayments(symbol, page),
    placeholderData: keepPreviousData,
    // Payments the service still loads are asked again in 5 seconds (review of group 7).
    refetchInterval: (query) =>
      query.state.data?.loading === true ? loadingRetryMs : marketRefreshMs,
  });
  const answer = payments.isError ? undefined : payments.data;
  return (
    <section className="flex flex-col gap-2 rounded-[10px] border border-line bg-panel px-4 py-3.5">
      <h3 className="text-[13px] font-bold">Выплаты</h3>
      {answer === undefined ? (
        <NoData />
      ) : answer.loading ? (
        <p className="text-[12px] text-muted">Сервис данных догружает выплаты пары…</p>
      ) : (
        <>
          <table aria-label="Выплаты" className="w-full text-[12px]">
            <thead>
              <tr className="text-left text-muted">
                <th className="py-1.5 font-normal">{`Время, ${zoneLabel()}`}</th>
                <th className="py-1.5 text-right font-normal">Ставка</th>
              </tr>
            </thead>
            <tbody>
              {answer.items.map((item) => {
                const rate = Number(item.rate);
                const tone =
                  rate < 0 ? 'text-err' : Math.abs(rate) >= highPayment ? 'text-warn' : 'text-text';
                return (
                  <tr key={Number(item.time)} className="border-t border-line/60">
                    <td className="py-1.5 font-mono">{momentText(item.time)}</td>
                    <td
                      className={`py-1.5 text-right font-mono ${tone} ${Math.abs(rate) >= highPayment ? 'font-semibold' : ''}`}
                    >
                      {fundingSumText(rate)}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
          <div className="flex items-center justify-end gap-3 text-[12px] text-muted">
            <Button
              variant="ghost"
              size="sm"
              disabled={page === 1}
              onClick={() => setPage(page - 1)}
            >
              Назад
            </Button>
            <span>{`Страница ${page}`}</span>
            <Button
              variant="ghost"
              size="sm"
              disabled={!answer.hasMore}
              onClick={() => setPage(page + 1)}
            >
              Дальше
            </Button>
          </div>
        </>
      )}
      <p className="text-[11px] text-faint">
        Выплата от 0.03 % по модулю выделена · отрицательная — шорты платят лонгам
      </p>
    </section>
  );
}

/**
 * The tab «Фандинг» of a pair (change redesign-pair-page, spec pair-funding-costs, mockup 38): the rate of the next payment
 * with its step and the time to it, the sums of 24 hours, 7, 30 and 365 days with the rate of a year, what a position pays
 * or gets, and the payments by page. Its requests go only while it is open (design.md, decision 11), renewed with the
 * page; a failure says that it has no data and is asked again at the next renewal.
 */
export function PairFunding({ symbol }: { readonly symbol: string }) {
  const read = useQuery({
    queryKey: ['pair-funding', symbol],
    queryFn: () => getPairFunding(symbol),
    // The funding the service still loads is asked again in 5 seconds, as the payments are (review of the stand).
    refetchInterval: (query) =>
      query.state.data?.loading === true ? loadingRetryMs : marketRefreshMs,
  });
  const funding = read.isError ? undefined : read.data;
  if (funding === undefined) {
    return <NoData />;
  }

  if (funding.loading) {
    return <p className="text-[12px] text-muted">Сервис данных догружает выплаты пары…</p>;
  }

  return (
    <div className="flex flex-col gap-4">
      <div className="grid grid-cols-1 gap-3 min-[640px]:grid-cols-3 min-[1200px]:grid-cols-5">
        <NowTile funding={funding} />
        {periodTitles.map(([days, title]) => {
          const period = funding.periods.find((item) => Number(item.days) === days);
          return period === undefined ? null : (
            <PeriodTile
              key={days}
              title={title}
              period={period}
              {...(days === 30 ? { annual: funding.annual ?? null } : {})}
            />
          );
        })}
      </div>
      <div className="grid grid-cols-1 items-start gap-4 min-[1200px]:grid-cols-2">
        <CostTable periods={funding.periods} />
        <Payments symbol={symbol} />
      </div>
    </div>
  );
}
