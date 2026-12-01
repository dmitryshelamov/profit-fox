import { useQuery } from '@tanstack/react-query';
import type { ReactNode } from 'react';

import { riskRefreshMs } from '@/api/risk';
import { closeReasons, getTradeEvents, type Trade, type TradeEvent, tradesKey } from '@/api/trades';
import { priceWords, signTone } from '@/pages/market/format';
import { localClockSeconds, localMoment } from '@/shared/time';

import { amountWords, currencyWord, signedIn } from './format';
import { isShare } from './tradeColumns';

/** The states in which a trade holds its pair: the feed is read again with the window. */
const holding = ['pending', 'open', 'closing', 'error'];

/** The tone of a fill or a close by its reason: as the column «Чем закрыта». */
const reasonTone: Readonly<Record<string, string>> = {
  target: 'text-ok',
  trailing: 'text-ok',
  milestone: 'text-ok',
  stop: 'text-err',
  liquidation: 'text-err',
  adl: 'text-err',
  halt: 'text-warn',
};

/** What an order is in words: «вход», «закрытие по сроку», «рубеж 1». */
function purposeWords(order: NonNullable<TradeEvent['order']>): string {
  if (order.purpose === 'milestone') {
    return `рубеж ${String(order.level ?? '')}`.trim();
  }

  if (order.purpose === 'close') {
    const reason = order.reason ? closeReasons[order.reason] : undefined;
    return reason ? `закрытие ${reason}` : 'закрытие';
  }

  return 'вход';
}

/** Where an order is now in words, for an order without its moments. */
const statusWords: Readonly<Record<string, string>> = {
  pending: 'записана',
  sent: 'принята биржей',
  filled: 'исполнена',
  rejected: 'отклонена',
  cancelled: 'отменена',
};

/** A number of the feed as the exchange gives it, without the noughts at the end: `0.4`, `1.26`. */
const quantityWords = (value: number | string) => String(Number(value));

/** The moment of an event: the time to the second today, with the day on another day (design.md, decision 4). */
function eventTime(ms: number, now: Date): string {
  const at = new Date(ms);
  const today =
    at.getFullYear() === now.getFullYear() &&
    at.getMonth() === now.getMonth() &&
    at.getDate() === now.getDate();
  return today
    ? localClockSeconds(ms)
    : `${localMoment(ms).split(' ')[0]} ${localClockSeconds(ms)}`;
}

interface Row {
  readonly text: ReactNode;
  readonly tone?: string;
  readonly note?: string;
  readonly numbers?: ReactNode;
  readonly fee?: string;
}

/**
 * An event as the line of the feed: its words, its tone, a small note under it, its numbers and its fee. A trade of a share
 * counts in roubles without leverage, and its funding is the carry charge of the broker (spec idea-trades «Плата за перенос
 * позиции»).
 */
function rowOf(event: TradeEvent, trade: Trade): Row {
  const share = isShare(trade);
  const order = event.order;
  const orderName = order ? `Заявка #${String(order.number)} ${purposeWords(order)}` : '';
  const orderNumbers = order
    ? order.price === null || order.price === undefined
      ? `${quantityWords(order.quantity)} · рынок`
      : `${quantityWords(order.quantity)} @ ${priceWords(order.price)}`
    : undefined;
  switch (event.kind) {
    case 'click':
      return {
        text: 'Вход по клику',
        numbers: share
          ? `${amountWords(event.amount ?? 0)} ₽`
          : `${quantityWords(event.amount ?? 0)} · ${String(event.leverage ?? '')}×`,
      };
    case 'order-written':
      return { text: `${orderName} — записана`, numbers: orderNumbers };
    case 'order-accepted':
      return { text: `${orderName} — принята биржей`, tone: 'text-muted' };
    case 'order-rejected':
      return {
        text: `${orderName} — отклонена`,
        tone: 'text-err',
        note: order?.refusal ?? undefined,
      };
    case 'order-cancelled':
      return {
        text: `${orderName} — отменена`,
        tone: 'text-muted',
        note: order?.refusal ?? undefined,
      };
    case 'order-state':
      return {
        text: `${orderName} — ${statusWords[order?.status ?? ''] ?? order?.status ?? ''}`,
        tone: order?.status === 'rejected' ? 'text-err' : undefined,
        note: [order?.refusal, 'одна строка: моментов приёма и окончания нет']
          .filter(Boolean)
          .join(' · '),
        numbers: orderNumbers,
      };
    case 'fill': {
      const fill = event.fill;
      const what =
        fill?.kind === 'entry'
          ? 'вход'
          : fill?.kind === 'increase'
            ? 'добавка на бирже'
            : (closeReasons[fill?.reason ?? ''] ?? 'выход');
      return {
        text: `Исполнение · ${what}`,
        tone: fill?.kind === 'entry' ? 'text-ok' : (reasonTone[fill?.reason ?? ''] ?? undefined),
        note: fill?.snapshot ? 'по снимку позиции' : undefined,
        numbers: fill ? `${quantityWords(fill.quantity)} @ ${priceWords(fill.price)}` : undefined,
        fee: fill ? Number(fill.fee).toFixed(2) : undefined,
      };
    }
    case 'funding':
      return {
        text: share ? 'Плата за перенос' : 'Фандинг',
        numbers: (
          <span className={signTone(event.funding)}>{signedIn(event.funding, trade.currency)}</span>
        ),
      };
    case 'closed':
      return {
        text: `Сделка закрыта · ${closeReasons[event.reason ?? ''] ?? '—'}`,
        tone: reasonTone[event.reason ?? ''] ?? 'text-muted',
      };
    default:
      return {
        text: `Сделка отменена${event.reason ? ` · ${event.reason}` : ''}`,
        tone: 'text-err',
      };
  }
}

/**
 * «События» in the window of a trade (change add-trade-events, design.md, decision 4; spec idea-trades «Лента событий
 * сделки», «Итоги ленты событий», «Лента открытой сделки»): the feed oldest first — time, event, quantity at price, fee —
 * and under it the fees and the funding, the numbers of the summary. It is read again every 5 s while the trade holds its
 * pair; an action of the window reads it again with the trade. A feed that does not read leaves the window working.
 */
export function TradeEvents({ trade }: { readonly trade: Trade }) {
  const query = useQuery({
    queryKey: [...tradesKey, 'events', trade.id],
    queryFn: () => getTradeEvents(trade.id),
    refetchInterval: holding.includes(trade.state) ? riskRefreshMs : false,
  });
  const feed = query.data;
  const now = new Date();
  const counted = feed?.events.some((event) => event.kind === 'fill' || event.kind === 'funding');

  return (
    <section
      aria-label="События"
      data-testid="trade-events"
      className="flex flex-col gap-2 border-t border-line pt-4"
    >
      <h3 className="flex items-baseline gap-2 text-xs font-semibold text-muted uppercase">
        События
        <span className="font-normal normal-case">
          старые сверху{holding.includes(trade.state) ? ' · обновляется раз в 5 с' : ''}
        </span>
      </h3>
      {feed === undefined ? (
        query.isError ? (
          <p data-testid="trade-events-error" className="text-err">
            Не удалось прочитать события: {query.error.message}
          </p>
        ) : (
          <p className="text-muted">Читаем события…</p>
        )
      ) : (
        <>
          <table className="w-full text-xs">
            <thead className="text-left text-[11px] whitespace-nowrap text-muted uppercase">
              <tr>
                <th className="py-1 pr-3 font-semibold">Время</th>
                <th className="py-1 pr-3 font-semibold">Событие</th>
                <th className="py-1 pr-3 font-semibold">Кол-во @ цена</th>
                <th className="py-1 font-semibold">Комиссия</th>
              </tr>
            </thead>
            <tbody>
              {feed.events.map((event, index) => {
                const row = rowOf(event, trade);
                return (
                  <tr key={index} data-testid="trade-event" className="align-top">
                    <td className="py-1 pr-3 font-mono whitespace-nowrap text-muted">
                      {eventTime(Number(event.at), now)}
                    </td>
                    <td className="py-1 pr-3">
                      <span className={row.tone}>{row.text}</span>
                      {row.note && <span className="block text-[11px] text-muted">{row.note}</span>}
                    </td>
                    <td className="py-1 pr-3 font-mono whitespace-nowrap">{row.numbers}</td>
                    <td className="py-1 font-mono">{row.fee}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
          {counted ? (
            <p
              data-testid="trade-event-totals"
              className="flex items-baseline gap-4 border-t border-line pt-2 text-xs"
            >
              <span>
                <span className="text-muted">Комиссии</span>{' '}
                <span className="font-mono">
                  {Number(feed.fees).toFixed(2)} {currencyWord(trade.currency)}
                </span>
              </span>
              <span>
                <span className="text-muted">
                  {isShare(trade) ? 'Плата за перенос' : 'Фандинг'}
                </span>{' '}
                <span className={`font-mono ${signTone(feed.funding)}`}>
                  {Number(feed.funding).toFixed(2)} {currencyWord(trade.currency)}
                </span>
              </span>
              <span className="flex-1" />
              <span className="text-[11px] text-muted">как в сводке</span>
            </p>
          ) : (
            <p className="text-[11px] text-muted">
              Исполнений нет — итогов комиссий и фандинга нет.
            </p>
          )}
        </>
      )}
    </section>
  );
}
