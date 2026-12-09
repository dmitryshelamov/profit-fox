import { useQuery } from '@tanstack/react-query';

import { getPairSpot, type PairSpot as PairSpotAnswer } from '@/api/market';

import { changeText, coinOf, netBuysText, signTone } from '../format';
import { marketRefreshMs } from '../MarketPage';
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

const periodNames: Readonly<Record<number, string>> = { 1: '1 час', 4: '4 часа', 24: '24 часа' };

/** A number with at most `digits` decimals and no trailing zeros: `3.1`, `1.14`. */
function trimmed(value: number, digits: number): string {
  return String(Number(value.toFixed(digits)));
}

/** An amount of dollars: billions with two decimals, millions whole, thousands whole — `3.1 млрд`, `98 млн`. */
function dollarsText(value: Value): string {
  if (none(value)) {
    return '—';
  }

  const amount = Number(value);
  if (Math.abs(amount) >= 1e9) {
    return `${trimmed(amount / 1e9, 2)} млрд`;
  }

  return Math.abs(amount) >= 1e6
    ? `${Math.round(amount / 1e6)} млн`
    : `${Math.round(amount / 1e3)} тыс`;
}

/** An amount of coins: millions with two decimals, thousands whole — `4.78 млн`, `412 тыс`. */
function coinsText(value: Value): string {
  if (none(value)) {
    return '—';
  }

  const amount = Number(value);
  if (Math.abs(amount) >= 1e6) {
    return `${trimmed(amount / 1e6, 2)} млн`;
  }

  return Math.abs(amount) >= 1e3 ? `${Math.round(amount / 1e3)} тыс` : trimmed(amount, 2);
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
 * contract and of the spot over 1, 4 and 24 hours with who leads the price, and the block of the open interest of the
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

  const coin = coinOf(symbol);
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
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <Tile
          title="Базис, фьючерс − спот"
          label="Базис"
          value={none(basis) ? '—' : changeText(basis, 2)}
          tone={none(basis) ? 'text-text' : signTone(basis)}
          {...(none(basis)
            ? {}
            : { note: Number(basis) >= 0 ? 'фьючерс дороже' : 'фьючерс дешевле' })}
        />
        <Tile
          title="Оборот, фьючерс / спот"
          label="Отношение оборотов"
          value={ratio}
          note={`${dollarsText(answer.contractTurnover)} $ · ${dollarsText(answer.spotTurnover)} $`}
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
            покупки по рынку минус продажи
          </span>
        </h3>
        <table aria-label="Чистые покупки: фьючерс и спот" className="w-full text-[12px]">
          <thead>
            <tr className="text-left text-muted">
              <th className="py-1.5 font-normal">Период</th>
              <th className="py-1.5 text-right font-normal">Фьючерс, $</th>
              <th className="py-1.5 text-right font-normal">Спот, $</th>
              <th className="py-1.5 text-right font-normal">Что происходит</th>
            </tr>
          </thead>
          <tbody>
            {answer.periods.map((period) => {
              const word = none(period.leader) ? undefined : leaderWords[period.leader];
              const amount = (value: Value) => (none(value) ? '—' : `${netBuysText(value)} $`);
              return (
                <tr key={period.hours} className="border-t border-line/60">
                  <td className="py-1.5">
                    {periodNames[Number(period.hours)] ?? `${period.hours} ч`}
                  </td>
                  <td className={`py-1.5 text-right font-mono ${signTone(period.contractNetBuys)}`}>
                    {amount(period.contractNetBuys)}
                  </td>
                  <td className={`py-1.5 text-right font-mono ${signTone(period.spotNetBuys)}`}>
                    {amount(period.spotNetBuys)}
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
