import { useQuery } from '@tanstack/react-query';

import { getPairSpot, type PairSpot as PairSpotAnswer } from '@/api/market';

import { changeText, coinOf, netBuysText, signTone, sizeText } from '../format';
import { marketRefreshMs } from '../MarketPage';
import { bookMoney, reachText } from './bookFormat';
import { NoData } from './NoData';

type Value = number | string | null | undefined;

const none = (value: Value): value is null | undefined => value === null || value === undefined;

/** The words of who leads the price (spec pair-spot «Кто ведёт цену»). */
const leaderWords: Readonly<Record<string, readonly [string, string]>> = {
  bothBuy: ['покупают оба рынка', 'text-ok'],
  bothSell: ['продают оба рынка', 'text-err'],
  futuresBuySpotSells: ['покупает фьючерс, спот продаёт', 'text-warn'],
  spotBuysFuturesSells: ['покупает спот, фьючерс продаёт', 'text-warn'],
};

/** The names of the eleven periods by their length in minutes (spec «Чистые покупки контракта и спота», mockup 42). */
const periodNames: Readonly<Record<number, string>> = {
  5: '5 минут',
  15: '15 минут',
  60: '1 час',
  240: '4 часа',
  720: '12 часов',
  1440: '24 часа',
  4320: '3 дня',
  10080: '7 дней',
  43200: '30 дней',
  129600: '3 месяца',
  525600: 'Год',
};

/**
 * A change to the period before in whole percent with its sign, `0 %` for one that rounds to zero, `+999 %` or `-999 %`
 * past 999 % by its size (spec «Изменение чистых покупок», mockup 42); a dash for none.
 */
function periodChangeText(value: Value): string {
  return none(value) ? '—' : changeText(Math.max(-9.99, Math.min(9.99, Number(value))), 0);
}

/** An amount of dollars: `3.1 млрд`, `98 млн`, `477`. */
function dollarsText(value: Value): string {
  return none(value) ? '—' : sizeText(Number(value));
}

/** An amount of coins, millions with two decimals: `4.78 млн`, `412 тыс`, `2`. */
function coinsText(value: Value): string {
  return none(value) ? '—' : sizeText(Number(value), 2);
}

/**
 * A spread of a book as a percent on one significant digit (spec pair-spot «Спред спота», mockup 42): `0.02 %`,
 * `0.004 %`; a dash for none.
 */
function spreadText(value: Value): string {
  return none(value) ? '—' : `${Number((Number(value) * 100).toPrecision(1))} %`;
}

/**
 * The depth of 1 % of a book in dollars, or its reach where it does not reach 1 % on a side (spec «Глубина спота»):
 * `1.8 млн $`, `книга до ±0.21 %`; a dash for none.
 */
function depthText(depth: Value, reach: Value): string {
  if (!none(depth)) {
    return `${bookMoney(depth)} $`;
  }

  return none(reach) ? '—' : `книга до ${reachText(reach)}`;
}

/** A tile of the tab (mockup 42): its caption, its value and a quiet line under it. */
function Tile({
  title,
  label,
  value,
  tone = 'text-text',
  note,
}: {
  readonly title: string;
  readonly label: string;
  readonly value: string;
  readonly tone?: string;
  readonly note?: string;
}) {
  return (
    <div
      role="group"
      aria-label={title}
      className="flex min-w-0 flex-col gap-1.5 rounded-[10px] border border-line bg-panel px-4 py-3"
    >
      <span className="text-[11px] font-semibold text-muted">{title}</span>
      <span aria-label={label} className={`font-mono text-[18px] ${tone}`}>
        {value}
      </span>
      {note !== undefined && <span className="text-[11px] text-faint">{note}</span>}
    </div>
  );
}

/** The block «OI монеты» (spec pair-spot «OI монеты»): each contract, their sum with two, and that inverse ones are not counted. */
function CoinInterest({
  answer,
  coin,
}: {
  readonly answer: PairSpotAnswer;
  readonly coin: string;
}) {
  const contracts = answer.interest;
  const many = contracts.length > 1;
  const sum = (pick: (contract: (typeof contracts)[number]) => Value) =>
    contracts.every((contract) => !none(pick(contract)))
      ? contracts.reduce((total, contract) => total + Number(pick(contract)), 0)
      : null;

  return (
    <section className="flex flex-col gap-2 rounded-[10px] border border-line bg-panel px-4 py-3.5">
      <h3 className="text-[13px] font-bold">OI монеты</h3>
      <table aria-label="OI монеты" className="w-full text-[12px]">
        <thead>
          <tr className="text-left text-muted">
            <th className="py-1.5 font-normal">Контракт</th>
            <th className="py-1.5 text-right font-normal">В монетах</th>
            <th className="py-1.5 text-right font-normal">В долларах</th>
            <th className="py-1.5 text-right font-normal">Доля</th>
          </tr>
        </thead>
        <tbody>
          {contracts.map((contract) => (
            <tr key={contract.symbol} className="border-t border-line/60">
              <td className="py-1.5">{`${contract.symbol} · ${contract.quote}`}</td>
              <td className="py-1.5 text-right font-mono">{`${coinsText(contract.coins)} ${coin}`}</td>
              <td className="py-1.5 text-right font-mono">{`${dollarsText(contract.usd)} $`}</td>
              <td className="py-1.5 text-right font-mono">
                {none(contract.share) ? '' : `${Math.round(Number(contract.share) * 100)} %`}
              </td>
            </tr>
          ))}
          {many && (
            <tr className="border-t border-line/60 font-semibold">
              <td className="py-1.5">Всего</td>
              <td className="py-1.5 text-right font-mono">{`${coinsText(sum((contract) => contract.coins))} ${coin}`}</td>
              <td className="py-1.5 text-right font-mono">{`${dollarsText(sum((contract) => contract.usd))} $`}</td>
              <td className="py-1.5" />
            </tr>
          )}
        </tbody>
      </table>
      <p className="text-[11px] text-faint">Инверсные контракты не учтены</p>
    </section>
  );
}

/**
 * The tab «Спот и монета» of a pair (change redesign-pair-page, spec pair-spot, mockup 42 without the spread and the depth
 * of the spot): the tiles of the basis, the turnovers and the open interest of the coin, the table of the net buys of the
 * contract and of the spot over eleven periods from 5 minutes to a year with their changes to the period before and who
 * leads the price, and the block of the open interest of the
 * coin. A coin without a spot pair on Bybit has that said and the block of its open interest only. Its request goes while
 * the tab is open, renewed with the header and asked again after a failure; a failure shows nothing of before.
 */
export function PairSpot({ symbol }: { readonly symbol: string }) {
  const read = useQuery({
    queryKey: ['pair-spot', symbol],
    queryFn: () => getPairSpot(symbol),
    refetchInterval: marketRefreshMs,
  });
  const answer = read.isError ? undefined : read.data;
  if (answer === undefined) {
    return <NoData />;
  }

  // The coin of the amounts of coins: that of the spot, PEPE for a contract of 1000 PEPE (review of group 9).
  const coin = answer.coin ?? coinOf(symbol);
  if (none(answer.spotSymbol)) {
    return (
      <div className="flex flex-col gap-4">
        <p className="text-[13px] text-muted">У монеты нет спота на Bybit</p>
        <CoinInterest answer={answer} coin={coin} />
      </div>
    );
  }

  const basis = answer.basis;
  const ratio =
    !none(answer.contractTurnover) && !none(answer.spotTurnover) && Number(answer.spotTurnover) > 0
      ? `×${(Number(answer.contractTurnover) / Number(answer.spotTurnover)).toFixed(1)}`
      : '—';
  const interestSum = answer.interest.every((contract) => !none(contract.usd))
    ? answer.interest.reduce((total, contract) => total + Number(contract.usd), 0)
    : null;

  return (
    <div className="flex flex-col gap-4">
      <div className="grid grid-cols-1 gap-3 min-[640px]:grid-cols-3 min-[900px]:grid-cols-5">
        <Tile
          title="Базис, фьючерс − спот"
          label="Базис"
          // A basis of exactly zero is neither dearer nor cheaper (review of group 9).
          value={none(basis) ? '—' : Number(basis) === 0 ? '0.00 %' : changeText(basis, 2)}
          tone={none(basis) ? 'text-text' : signTone(basis)}
          {...(none(basis) || Number(basis) === 0
            ? {}
            : { note: Number(basis) > 0 ? 'фьючерс дороже' : 'фьючерс дешевле' })}
        />
        <Tile
          title="Оборот, фьючерс / спот"
          label="Отношение оборотов"
          value={ratio}
          note={`${dollarsText(answer.contractTurnover)} $ · ${dollarsText(answer.spotTurnover)} $`}
        />
        {/* Change add-pair-order-book (spec «Спред спота», «Глубина спота»): the books of the spot and the contract. */}
        <Tile
          title="Спред спота"
          label="Спред спота"
          value={spreadText(answer.spotSpread)}
          note={`фьючерса ${spreadText(answer.contractSpread)}`}
        />
        <Tile
          title="Глубина спота ±1 %"
          label="Глубина спота"
          value={depthText(answer.spotDepth, answer.spotReach)}
          note={
            none(answer.contractDepth) && !none(answer.contractReach)
              ? `фьючерса: ${depthText(null, answer.contractReach)}`
              : `фьючерса ${depthText(answer.contractDepth, null)}`
          }
        />
        <Tile
          title="OI по монете, Bybit"
          label="OI монеты"
          value={`${dollarsText(interestSum)} $`}
          note={answer.interest
            .map((contract) => `${contract.quote} ${dollarsText(contract.usd)}`)
            .join(' · ')}
        />
      </div>
      <section className="flex flex-col gap-2 rounded-[10px] border border-line bg-panel px-4 py-3.5">
        <h3 className="text-[13px] font-bold">
          Чистые покупки: фьючерс и спот
          <span className="ml-3 text-[11px] font-normal text-faint">
            покупки по рынку минус продажи · изменение — к прошлому такому же периоду
          </span>
        </h3>
        <table aria-label="Чистые покупки: фьючерс и спот" className="w-full text-[12px]">
          <thead>
            <tr className="text-left text-muted">
              <th className="py-1.5 font-normal">Период</th>
              <th className="py-1.5 text-right font-normal">Фьючерс, $</th>
              <th className="py-1.5 text-right font-normal">Изменение</th>
              <th className="py-1.5 text-right font-normal">Спот, $</th>
              <th className="py-1.5 text-right font-normal">Изменение</th>
              <th className="py-1.5 text-right font-normal">Что происходит</th>
            </tr>
          </thead>
          <tbody>
            {answer.periods.map((period) => {
              const word = none(period.leader) ? undefined : leaderWords[period.leader];
              const amount = (value: Value) => (none(value) ? '—' : `${netBuysText(value)} $`);
              return (
                <tr key={Number(period.minutes)} className="border-t border-line/60">
                  <td className="py-1.5">
                    {periodNames[Number(period.minutes)] ?? `${period.minutes} мин`}
                  </td>
                  <td className={`py-1.5 text-right font-mono ${signTone(period.contractNetBuys)}`}>
                    {amount(period.contractNetBuys)}
                  </td>
                  <td className="py-1.5 text-right font-mono text-muted">
                    {periodChangeText(period.contractChange)}
                  </td>
                  <td className={`py-1.5 text-right font-mono ${signTone(period.spotNetBuys)}`}>
                    {amount(period.spotNetBuys)}
                  </td>
                  <td className="py-1.5 text-right font-mono text-muted">
                    {periodChangeText(period.spotChange)}
                  </td>
                  <td className={`py-1.5 text-right ${word?.[1] ?? ''}`}>{word?.[0] ?? ''}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </section>
      <CoinInterest answer={answer} coin={coin} />
    </div>
  );
}
