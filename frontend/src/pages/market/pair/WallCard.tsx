import type { BookWall } from '@/api/market';

import { coinOf, momentText } from '../format';
import { ageText, bookMoney, lostHint, wallStatusWords } from './bookFormat';

/** An amount of dollars of the card: `0.80 млн $`, `0 $`. */
function dollars(value: number | string): string {
  return Number(value) === 0 ? '0 $' : `${bookMoney(value, 2)} $`;
}

/** A share of what was placed, whole percents: `0 %`. */
function shareOf(part: number | string, whole: number | string): string {
  return Number(whole) > 0 ? `${Math.round((Number(part) / Number(whole)) * 100)} %` : '0 %';
}

/** Coins with spaces between the thousands: `3 333`. */
function coins(value: number | string): string {
  return Math.round(Number(value))
    .toString()
    .replace(/\B(?=(\d{3})+(?!\d))/g, ' ');
}

/** The words of the number of trades: `0 сделок`, `1 сделка`, `3 сделки`. */
function tradesText(count: number): string {
  const tens = count % 100;
  const ones = count % 10;
  const word =
    tens >= 11 && tens <= 14
      ? 'сделок'
      : ones === 1
        ? 'сделка'
        : ones >= 2 && ones <= 4
          ? 'сделки'
          : 'сделок';
  return `${count} ${word}`;
}

/**
 * The card of a wall under the cursor (change add-pair-order-book, spec pair-indicators «Карточка стены», mockup 43): the
 * exchange and the pair, the side, the price and its distance from the price of the pair, the status, what was placed,
 * remains, was filled with its trades and was cancelled — in dollars and in coins —, when it came and how long it stands.
 */
export function WallCard({
  symbol,
  wall,
  digits = 2,
}: {
  readonly symbol: string;
  readonly wall: BookWall;
  readonly digits?: number;
}) {
  const coin = coinOf(symbol);
  const [word, tone] = wallStatusWords[wall.status] ?? [wall.status, 'text-muted'];
  const distance = Number(wall.distance ?? 0) * 100;
  const fills = Number(wall.fills);
  const open = wall.endedAt === null;
  return (
    <div
      role="dialog"
      aria-label="Стена"
      className="pointer-events-none flex w-64 flex-col gap-1 rounded-[10px] border border-line bg-panel px-3 py-2.5 text-[12px] shadow-lg"
    >
      <div className="flex justify-between text-[11px] text-muted">
        <span>Bybit · бессрочный</span>
        <span>{symbol}</span>
      </div>
      <div className="flex items-baseline justify-between">
        <span className={`font-semibold ${wall.side === 'bid' ? 'text-ok' : 'text-err'}`}>
          {wall.side === 'bid' ? 'стена покупок' : 'стена продаж'}
        </span>
        <span className="font-mono font-semibold">{Number(wall.price).toFixed(digits)}</span>
      </div>
      <div className="flex justify-between text-muted">
        <span>{`${distance > 0 ? '+' : ''}${distance.toFixed(1)} % от цены`}</span>
        <span
          aria-label="Статус"
          className={tone}
          title={wall.status === 'lost' ? lostHint : undefined}
        >
          {word}
        </span>
      </div>
      <div className="font-mono">{`Было ${dollars(wall.placedUsd)} · ${coins(wall.placed)} ${coin}`}</div>
      <div className="font-mono">{`Осталось ${dollars(wall.remainingUsd)}`}</div>
      <div className="font-mono">{`Исполнено ${dollars(wall.filledUsd)} · ${tradesText(fills)} · ${shareOf(wall.filled, wall.placed)}`}</div>
      <div className="font-mono">{`Снято ${dollars(wall.cancelledUsd)} · ${shareOf(wall.cancelled, wall.placed)}`}</div>
      <div className="text-muted">
        {`${momentText(wall.startedAt)} · ${open ? 'стоит' : 'простояла'} ${ageText(wall.seconds)}`}
      </div>
    </div>
  );
}
