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
import { fundingSumText, momentText, priceWords } from '../format';
import { marketRefreshMs } from '../MarketPage';
import { NoData } from './NoData';
import { untilPayment } from './PairHeader';

type Period = PairFundingAnswer['periods'][number];
type Recent = PairFundingAnswer['recent'][number];

/** The tiles of the periods (mockup 38), by their length in days. */
const periodTitles: readonly (readonly [number, string])[] = [
  [1, 'Накоплено за 24 ч'],
  [7, 'За 7 дней'],
  [30, 'За 30 дней'],
  [365, 'За год'],
];

/** The periods whose tiles have their rate of a year (spec «Годовая ставка»). */
const annualDays: readonly number[] = [7, 30];

/** The sums of the position of the table of its cost, 10 000 $ chosen first (spec «Цена удержания позиции»). */
const sizes: readonly (readonly [number, string])[] = [
  [1_000, '1 000 $'],
  [10_000, '10 000 $'],
  [100_000, '100 000 $'],
];

/** The rows of the table of the cost: 24 hours, 7 and 30 days and a year. */
const costPeriods: readonly (readonly [number, string])[] = [
  [1, '24 часа'],
  [7, '7 дней'],
  [30, '30 дней'],
  [365, 'Год'],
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

/**
 * What a side of a position gets, a negative amount what it pays (spec «Слова платежа и получения»): «получает 21.40 $»
 * green, «платит 21.40 $» red, `0.00 $` without a word for one that rounds to zero.
 */
function costText(amount: number): { readonly text: string; readonly tone: string } {
  const rounded = Math.round(amount * 100) / 100;
  if (rounded === 0) {
    return { text: '0.00 $', tone: 'text-muted' };
  }

  return rounded > 0
    ? { text: `получает ${rounded.toFixed(2)} $`, tone: 'text-ok' }
    : { text: `платит ${Math.abs(rounded).toFixed(2)} $`, tone: 'text-err' };
}

/**
 * A rate of a year in percent with one decimal (mockup 38): `20.1 %` without a plus, `-4.4 %` with the hyphen of the rates
 * beside it (review of the stand), `0.0 %` for one that rounds to zero.
 */
export function annualText(annual: number | string): string {
  const percent = Number((Number(annual) * 100).toFixed(1));
  return percent === 0 ? '0.0 %' : `${percent.toFixed(1)} %`;
}

/** The tone of a payment: a negative one red, one of 0.03 % and more by its size lit (spec «Таблица выплат»). */
function paymentTone(rate: number): string {
  return rate < 0 ? 'text-err' : Math.abs(rate) >= highPayment ? 'text-warn' : 'text-text';
}

/** The tone of a sum of rates: what the shorts got green, what the longs paid lit, nothing faint. */
function sumTone(sum: number): string {
  return sum === 0 ? 'text-faint' : sum < 0 ? 'text-ok' : 'text-warn';
}

/** Over how many days a sum is counted for a pair younger than its period: « · за 80 д», « · меньше суток» or nothing. */
function coveredMark(period: Period | undefined): string {
  if (period === undefined || Number(period.count) === 0) {
    return '';
  }

  const covered = Number(period.coveredDays);
  return covered >= Number(period.days)
    ? ''
    : covered === 0
      ? ' · меньше суток'
      : ` · за ${covered} д`;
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

/**
 * The rate of the next payment, its step with the rate of a year of the rate — the rate times 8760 over the step in hours
 * — and the time to it (spec «Текущая ставка и шаг выплат»).
 */
function NowTile({ funding }: { readonly funding: PairFundingAnswer }) {
  const now = useNow();
  const step =
    funding.stepHours == null || Number(funding.stepHours) <= 0 ? null : Number(funding.stepHours);
  return (
    <Tile title="Текущая ставка">
      <span aria-label="Ставка" className="font-mono text-[18px] text-warn">
        {funding.rate == null ? '—' : fundingSumText(funding.rate)}
      </span>
      <span className="text-[11px] text-faint">
        <span aria-label="Шаг">{step === null ? '—' : `раз в ${Number(step.toFixed(2))} ч`}</span>
        {step !== null &&
          funding.rate != null &&
          ` · ${annualText((Number(funding.rate) * 8760) / step)} годовых`}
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
 * A tile of a period (spec «Суммы выплат за периоды», «Годовая ставка»): the sum of the rates and the number of payments,
 * over how many days the sum is counted for a pair younger than the period, the rate of a year of 7 and 30 days when the
 * history covers them, and for the year who paid.
 */
function PeriodTile({ title, period }: { readonly title: string; readonly period: Period }) {
  const days = Number(period.days);
  const sum = Number(period.sum);
  const covered = Number(period.count) > 0 && Number(period.coveredDays) >= days;
  return (
    <Tile title={title}>
      <span
        aria-label="Сумма"
        className={`font-mono text-[18px] ${sum < 0 ? 'text-ok' : 'text-warn'}`}
      >
        {fundingSumText(period.sum)}
      </span>
      <span className="text-[11px] text-faint">
        {paymentsWord(Number(period.count))}
        {/* A pair without a single payment covers no day: no «за 0 д» (review of group 7); fewer days than the period
            covered: over how many days the sum is (review of the stand). */}
        {coveredMark(period)}
        {annualDays.includes(days) && covered && ` · ${annualText((sum * 365) / days)} годовых`}
      </span>
      {days === 365 && sum !== 0 && (
        <span aria-label="Кто платил" className="text-[11px] text-faint">
          {sum > 0 ? 'лонги платили шортам' : 'шорты платили лонгам'}
        </span>
      )}
    </Tile>
  );
}

/**
 * What a long and a short of 1 000, 10 000 or 100 000 USDT — 10 000 chosen first — pay or get over 24 hours, 7 and 30
 * days and a year, and the sum of the rates of each (spec «Цена удержания позиции», «Слова платежа и получения»): a
 * positive sum the long pays and the short gets. The row of the year tells over how many days it is counted for a pair
 * younger than a year.
 */
function CostTable({ periods }: { readonly periods: readonly Period[] }) {
  const [size, setSize] = useState(10_000);
  const periodOf = (days: number) => periods.find((period) => Number(period.days) === days);
  const label = sizes.find(([value]) => value === size)?.[1] ?? '';
  return (
    <section className="flex flex-col gap-2 rounded-[10px] border border-line bg-panel px-4 py-3.5">
      <h3 className="text-[13px] font-bold">Цена удержания позиции</h3>
      <span className="text-[11px] text-muted">Сумма позиции</span>
      <div role="group" aria-label="Сумма позиции" className="flex gap-2">
        {sizes.map(([value, name]) => (
          <button
            key={value}
            type="button"
            aria-pressed={value === size}
            onClick={() => setSize(value)}
            className={`rounded-full border px-3 py-1 font-mono text-[12px] ${value === size ? 'border-line bg-panel-2 text-text' : 'border-line text-muted hover:text-text'}`}
          >
            {name}
          </button>
        ))}
      </div>
      <span className="pt-1 text-[12px] text-muted">{`Лонг на ${label}`}</span>
      <table aria-label="Цена удержания позиции" className="w-full text-[12px]">
        <thead>
          <tr className="text-left text-muted">
            <th className="py-1.5 font-normal">Срок</th>
            <th className="py-1.5 text-right font-normal">Лонг</th>
            <th className="py-1.5 text-right font-normal">Шорт</th>
            <th className="py-1.5 text-right font-normal">Ставка</th>
          </tr>
        </thead>
        <tbody>
          {costPeriods.map(([days, name]) => {
            const period = periodOf(days);
            const sum = Number(period?.sum ?? 0);
            const long = costText(-sum * size);
            const short = costText(sum * size);
            return (
              <tr key={days} className="border-t border-line/60">
                <th scope="row" className="py-1.5 text-left font-normal">
                  {name}
                  {days === 365 && (
                    <span className="text-[11px] text-faint">{coveredMark(period)}</span>
                  )}
                </th>
                <td className={`py-1.5 text-right font-mono ${long.tone}`}>{long.text}</td>
                <td className={`py-1.5 text-right font-mono ${short.tone}`}>{short.text}</td>
                <td className={`py-1.5 text-right font-mono ${sumTone(sum)}`}>
                  {fundingSumText(sum)}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
      <p className="text-[11px] text-faint">
        По прошлым выплатам Bybit; будущие ставки будут другими
      </p>
    </section>
  );
}

/** The size of the drawing of the chart of the payments, stretched to the width of the block. */
const chartWidth = 600;
const chartHeight = 160;

/** The width of the scale of the line of 7 days right of the chart, in pixels. */
const scaleWidth = 72;

/**
 * The payments of the last 30 days as bars from zero — green above it, red below, those of 0.03 % and more by their size
 * brighter — and the line of the sum of their 7 days on a scale of its own, written on the right in its color — its
 * maximum, zero and minimum — with its zero dashed (spec «График выплат», review of group 11).
 */
function PaymentsChart({ recent }: { readonly recent: readonly Recent[] }) {
  if (recent.length === 0) {
    return <p className="text-[12px] text-muted">Выплат за 30 дней нет</p>;
  }

  const rates = recent.map((payment) => Number(payment.rate));
  const sums = recent.map((payment) => Number(payment.accumulated7d));
  const scale = (values: readonly number[]) => {
    const top = Math.max(0, ...values);
    const bottom = Math.min(0, ...values);
    const span = top - bottom || 1;
    return (value: number) => ((top - value) / span) * chartHeight;
  };
  const rateY = scale(rates);
  const sumY = scale(sums);
  const step = chartWidth / recent.length;
  const zero = rateY(0);
  // The labels of the scale of the line: its maximum, zero and minimum, each once.
  const marks = [Math.max(0, ...sums), 0, Math.min(0, ...sums)].filter(
    (value, index, all) => all.indexOf(value) === index,
  );
  return (
    <div className="flex flex-col gap-1">
      <div className="flex gap-1">
        <svg
          role="img"
          aria-label="График выплат"
          viewBox={`0 0 ${chartWidth} ${chartHeight}`}
          preserveAspectRatio="none"
          className="h-40 min-w-0 flex-1"
        >
          <line
            x1={0}
            x2={chartWidth}
            y1={zero}
            y2={zero}
            className="stroke-line"
            strokeWidth={1}
          />
          <line
            data-line="accumulated-zero"
            x1={0}
            x2={chartWidth}
            y1={sumY(0)}
            y2={sumY(0)}
            className="stroke-warn"
            strokeOpacity={0.6}
            strokeWidth={1}
            strokeDasharray="4 4"
            vectorEffect="non-scaling-stroke"
          />
          {recent.map((payment, index) => {
            const rate = rates[index]!;
            const bright = Math.abs(rate) >= highPayment;
            const y = rateY(rate);
            return (
              <rect
                key={Number(payment.time)}
                data-payment=""
                {...(bright ? { 'data-bright': '' } : {})}
                x={index * step + step * 0.15}
                width={step * 0.7}
                y={Math.min(y, zero)}
                height={Math.max(Math.abs(zero - y), 0.5)}
                className={rate >= 0 ? 'fill-ok' : 'fill-err'}
                opacity={bright ? 1 : 0.45}
              >
                <title>{`${momentText(payment.time)} · ${fundingSumText(rate)}`}</title>
              </rect>
            );
          })}
          <polyline
            data-line="accumulated"
            points={sums.map((sum, index) => `${index * step + step / 2},${sumY(sum)}`).join(' ')}
            fill="none"
            className="stroke-warn"
            strokeWidth={1.5}
            vectorEffect="non-scaling-stroke"
          />
        </svg>
        {/* A drawing of its own at the size it is shown, so that the labels are not stretched with the chart. */}
        <svg
          aria-label="Шкала накопленного"
          viewBox={`0 0 ${scaleWidth} ${chartHeight}`}
          width={scaleWidth}
          height={chartHeight}
          className="h-40 shrink-0"
        >
          {marks.map((value) => (
            <text
              key={value}
              x={4}
              y={Math.min(chartHeight - 6, Math.max(6, sumY(value)))}
              dominantBaseline="middle"
              className="fill-warn font-mono text-[10px]"
            >
              {fundingSumText(value)}
            </text>
          ))}
        </svg>
      </div>
      <p className="text-[11px] text-faint">
        {`Столбцы — выплаты за 30 д · линия — накоплено за 7 д, ${fundingSumText(sums[sums.length - 1])} на последней`}
      </p>
    </div>
  );
}

/**
 * The payments of the pair, the newest first, 50 a page (spec «Таблица выплат»): a rate of 0.03 % and more by its size
 * is lit, a negative one red.
 */
function Payments({
  symbol,
  recent,
}: {
  readonly symbol: string;
  readonly recent: readonly Recent[];
}) {
  const [page, setPage] = useState(1);
  // The view of the payments, held while the tab is open (spec «График выплат»).
  const [chart, setChart] = useState(false);
  const payments = useQuery({
    queryKey: ['pair-funding-payments', symbol, page],
    queryFn: () => getPairFundingPayments(symbol, page),
    // No page of the table is asked while the chart is chosen (review of group 11).
    enabled: !chart,
    placeholderData: keepPreviousData,
    // Payments the service still loads are asked again in 5 seconds (review of group 7).
    refetchInterval: (query) =>
      query.state.data?.loading === true ? loadingRetryMs : marketRefreshMs,
  });
  const answer = payments.isError ? undefined : payments.data;
  return (
    <section className="flex flex-col gap-2 rounded-[10px] border border-line bg-panel px-4 py-3.5">
      <div className="flex items-center justify-between gap-3">
        <h3 className="text-[13px] font-bold">Выплаты</h3>
        <div role="group" aria-label="Вид выплат" className="flex rounded-md bg-panel-2 p-0.5">
          {(
            [
              [false, 'Таблица'],
              [true, 'График'],
            ] as const
          ).map(([value, name]) => (
            <button
              key={name}
              type="button"
              aria-pressed={chart === value}
              onClick={() => setChart(value)}
              className={`rounded px-3 py-1 text-[12px] ${chart === value ? 'bg-panel text-text' : 'text-muted hover:text-text'}`}
            >
              {name}
            </button>
          ))}
        </div>
      </div>
      {chart ? (
        <PaymentsChart recent={recent} />
      ) : answer === undefined ? (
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
                <th className="py-1.5 text-right font-normal">Годовых</th>
                <th className="py-1.5 text-right font-normal">Накоплено за 7 д</th>
                <th className="py-1.5 text-right font-normal">Цена</th>
              </tr>
            </thead>
            <tbody>
              {answer.items.map((item) => {
                const rate = Number(item.rate);
                const lit = `${paymentTone(rate)} ${Math.abs(rate) >= highPayment ? 'font-semibold' : ''}`;
                return (
                  <tr key={Number(item.time)} className="border-t border-line/60">
                    <td className="py-1.5 font-mono">{momentText(item.time)}</td>
                    <td className={`py-1.5 text-right font-mono ${lit}`}>{fundingSumText(rate)}</td>
                    {/* Spec «Колонки таблицы выплат»: the rate of a year lit as the rate. */}
                    <td className={`py-1.5 text-right font-mono ${lit}`}>
                      {item.annual == null ? '—' : annualText(item.annual)}
                    </td>
                    <td className="py-1.5 text-right font-mono">
                      {fundingSumText(item.accumulated7d)}
                    </td>
                    <td className="py-1.5 text-right font-mono text-muted">
                      {priceWords(item.price)}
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
 * with its step, its rate of a year and the time to it, the sums of 24 hours, 7, 30 and 365 days with the rates of a year
 * of 7 and 30 days and who paid over the year, what a position of the chosen sum pays or gets, and the payments by page
 * or as a chart of 30 days. Its requests go only while it is open (design.md, decision 11), renewed with the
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
            <PeriodTile key={days} title={title} period={period} />
          );
        })}
      </div>
      <div className="grid grid-cols-1 items-start gap-4 min-[1200px]:grid-cols-2">
        <CostTable periods={funding.periods} />
        <Payments symbol={symbol} recent={funding.recent} />
      </div>
    </div>
  );
}
