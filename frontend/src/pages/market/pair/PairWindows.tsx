import type { MarketPair, PairLiquidations, PairLongShort } from '@/api/market';
import { Table, Td, Th, Tr } from '@/shared/ui/Table';

import {
  amountText,
  buyShareText,
  buyShareTone,
  changeText,
  changeTone,
  coinOf,
  countText,
  currencySign,
  fundingSumText,
  liquidationText,
  netBuysText,
  pointsText,
  pointsTone,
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
  /** A quiet word after the value: «неполные» for liquidations with minutes heard not wholly. */
  readonly note?: (window: PairWindow) => string | null;
}

/** The caption of a window: `5 мин` under an hour, `4 ч` from it. */
function lengthText(minutes: number): string {
  return minutes < 60 ? `${minutes} мин` : `${minutes / 60} ч`;
}

/**
 * The ten windows of 5 minutes to 24 hours of a pair (change redesign-pair-page, spec pair-windows «Таблица окон на
 * странице пары», mockup 34): the price, the turnover, the volume, the share of buys, the net buys, the open interest, the
 * liquidations of longs and of shorts with «неполные» for minutes heard not wholly, the change of the share of longs in
 * points, the funding paid and the status, from the same answers as the header; the liquidations that did not come stand
 * with dashes (spec «Ликвидации не пришли»). A share of MOEX has the rows of the price, the turnover, the volume, the share
 * of buys and the net buys only; a snapshot without windows has no table.
 */
export function PairWindows({
  symbol,
  pair,
  longShort,
  liquidations,
}: {
  readonly symbol: string;
  readonly pair: MarketPair;
  /** The long/short ratio of the pair: its change in each window (change redesign-pair-page). */
  readonly longShort?: PairLongShort;
  /** The liquidations of the pair in each window; undefined until they answer and after a failure. */
  readonly liquidations?: PairLiquidations;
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
  // The liquidations of a window, in their answer by its length (spec pair-liquidations «Ликвидации в окне»).
  const liquidationsOf = (window: PairWindow) =>
    liquidations === undefined || liquidations.loading
      ? undefined
      : liquidations.windows.find((item) => Number(item.minutes) === Number(window.minutes));
  const liquidationRow = (caption: string, side: 'longs' | 'shorts'): WindowRow => ({
    caption,
    text: (window) => {
      const found = liquidationsOf(window);
      return found === undefined ? '—' : liquidationText(found[side]);
    },
    tone: (window) => {
      const found = liquidationsOf(window);
      return found === undefined || Number(found[side]) === 0
        ? 'text-faint'
        : side === 'longs'
          ? 'text-err'
          : 'text-ok';
    },
    note: (window) => (liquidationsOf(window)?.incomplete === true ? 'неполные' : null),
  });
  const rows: readonly WindowRow[] = [
    {
      caption: 'Цена',
      text: (window) => changeText(window.change),
      tone: (window) => changeTone(window.change),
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
            tone: (window: PairWindow) => changeTone(window.openInterestChange, 1),
          },
          liquidationRow('Ликвидации лонгов, $', 'longs'),
          liquidationRow('Ликвидации шортов, $', 'shorts'),
          {
            caption: 'Лонги, аккаунты',
            text: (window: PairWindow) => pointsText(changeOf(window)),
            tone: (window: PairWindow) => pointsTone(changeOf(window)),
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
              <th
                scope="row"
                className="py-2.5 pl-5 text-left align-top font-normal whitespace-nowrap text-muted"
              >
                {row.caption}
              </th>
              {windows.map((window) => (
                <Td
                  key={window.minutes}
                  className={`py-2.5 text-right align-top whitespace-nowrap ${row.words === true ? '' : 'font-mono'} ${row.tone(window)}`}
                >
                  {row.text(window)}
                  {/* «неполные» small on a second line under the number, so the table fits its block (defect 2). */}
                  {row.note?.(window) != null && (
                    <>
                      {' '}
                      <span className="block font-sans text-[10px] leading-3 text-faint">
                        {row.note(window)}
                      </span>
                    </>
                  )}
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
