import type { MarketPair, PairLongShort } from '@/api/market';
import { Table, Td, Th, Tr } from '@/shared/ui/Table';

import {
  amountText,
  buyShareText,
  buyShareTone,
  changeText,
  coinOf,
  countText,
  currencySign,
  fundingSumText,
  netBuysText,
  pointsText,
  signTone,
  statusTone,
  statusWords,
} from '../format';
import { NoData } from './NoData';

type PairWindow = NonNullable<MarketPair['windows']>[number];

/** A row of the table of windows: its caption, the words of a value and their tone. */
interface WindowRow {
  readonly caption: string;
  readonly text: (window: PairWindow) => string;
  readonly tone: (window: PairWindow) => string;
  /** Words, not figures: the status is written in the font of the text, as the mockup does. */
  readonly words?: boolean;
}

/** The caption of a window: `5 мин` under an hour, `4 ч` from it. */
function lengthText(minutes: number): string {
  return minutes < 60 ? `${minutes} мин` : `${minutes / 60} ч`;
}

/**
 * The ten windows of 5 minutes to 24 hours of a pair (change redesign-pair-page, spec pair-windows «Таблица окон на
 * странице пары», mockup 34): the price, the turnover, the volume, the share of buys, the net buys, the open interest, the
 * liquidations, the change of the share of longs in points, the funding paid and the status, from the same answers as
 * the header. The liquidations of the windows come with their data (task 5.7) and stand with dashes until then. A share
 * of MOEX has the
 * rows of the price, the turnover, the volume, the share of buys and the net buys only; a snapshot without windows has no
 * table.
 */
export function PairWindows({
  symbol,
  pair,
  longShort,
}: {
  readonly symbol: string;
  readonly pair: MarketPair;
  /** The long/short ratio of the pair: its change in each window (change redesign-pair-page). */
  readonly longShort?: PairLongShort;
}) {
  const windows = pair.windows ?? [];
  if (windows.length === 0) {
    return <NoData />;
  }

  const share = pair.exchange === 'tinvest';
  const plain = () => 'text-text';
  const currency = share ? currencySign(pair.currency).trim() : '$';
  // The change of the share of longs of a window, in the answer of the ratio by its length (spec pair-long-short «Изменение
  // доли лонгов в окне»).
  const changeOf = (window: PairWindow) =>
    longShort?.windows.find((item) => Number(item.minutes) === Number(window.minutes))?.change ??
    null;
  // The rows of data the page does not have yet: a dash in every window.
  const pending = (caption: string): WindowRow => ({
    caption,
    text: () => '—',
    tone: () => 'text-faint',
  });
  const rows: readonly WindowRow[] = [
    {
      caption: 'Цена',
      text: (window) => changeText(window.change),
      tone: (window) => signTone(window.change),
    },
    {
      caption: `Оборот, ${currency}`,
      text: (window) => amountText(window.turnover),
      tone: plain,
    },
    {
      caption: share ? 'Объём' : `Объём, ${coinOf(symbol)}`,
      text: (window) => countText(window.volume),
      tone: plain,
    },
    {
      caption: 'Доля покупок',
      text: (window) => buyShareText(window.buyShare),
      tone: (window) => buyShareTone(window.buyShare),
    },
    {
      caption: `Чистые покупки, ${currency}`,
      text: (window) => netBuysText(window.netBuys),
      tone: (window) => signTone(window.netBuys),
    },
    ...(share
      ? []
      : [
          {
            caption: 'OI',
            text: (window: PairWindow) => changeText(window.openInterestChange, 1),
            tone: (window: PairWindow) => signTone(window.openInterestChange),
          },
          pending('Ликвидации лонгов, $'),
          pending('Ликвидации шортов, $'),
          {
            caption: 'Лонги, аккаунты',
            text: (window: PairWindow) => pointsText(changeOf(window)),
            tone: (window: PairWindow) => signTone(changeOf(window)),
          },
          {
            caption: 'Фандинг, выплаты',
            text: (window: PairWindow) => fundingSumText(window.fundingSum),
            tone: (window: PairWindow) =>
              fundingSumText(window.fundingSum) === '0' ? 'text-faint' : 'text-warn',
          },
          {
            caption: 'Статус',
            text: (window: PairWindow) =>
              window.status === null ? '—' : (statusWords[window.status] ?? '—'),
            tone: (window: PairWindow) => `text-[12px] ${statusTone(window.status)}`,
            words: true,
          },
        ]),
  ];

  return (
    <section className="flex flex-col gap-2">
      <Table label="Окна пары">
        <thead>
          <tr>
            <Th>Окно</Th>
            {windows.map((window) => (
              <Th key={window.minutes} className="text-right">
                {/* The lengths in lower case, as the mockup writes «5 мин»; the captions of a table are upper case. */}
                <span className="normal-case">{lengthText(Number(window.minutes))}</span>
              </Th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <Tr key={row.caption} className="h-9">
              <th scope="row" className="pl-5 text-left font-normal whitespace-nowrap text-muted">
                {row.caption}
              </th>
              {windows.map((window) => (
                <Td
                  key={window.minutes}
                  className={`text-right whitespace-nowrap ${row.words === true ? '' : 'font-mono'} ${row.tone(window)}`}
                >
                  {row.text(window)}
                </Td>
              ))}
            </Tr>
          ))}
        </tbody>
      </Table>
      {!share && (
        <p className="text-[11px] text-faint">
          Статус: цена ↑ и OI ↑ — набор лонгов · цена ↓ и OI ↑ — набор шортов · цена ↑ и OI ↓ —
          закрытие шортов · цена ↓ и OI ↓ — закрытие лонгов
        </p>
      )}
      <p className="text-[11px] text-faint">
        {share
          ? 'Окна скользят поминутно до последней закрытой минуты · оборот и объём — по минутам со сделками · чистые покупки — покупки по рынку минус продажи'
          : 'Окна скользят поминутно до последней закрытой минуты · чистые покупки — покупки по рынку минус продажи · фандинг — сумма выплат в окне · OI — от точки на начало окна'}
      </p>
    </section>
  );
}
