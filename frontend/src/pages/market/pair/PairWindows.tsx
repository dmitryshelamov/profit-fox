import type { MarketPair } from '@/api/market';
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
  signTone,
} from '../format';
import { NoData } from './NoData';

type PairWindow = NonNullable<MarketPair['windows']>[number];

/** A row of the table of windows: its caption, the words of a value and their tone. */
interface WindowRow {
  readonly caption: string;
  readonly text: (window: PairWindow) => string;
  readonly tone: (window: PairWindow) => string;
}

/**
 * The windows of 1 to 24 hours of a pair (change add-pair-window-stats, spec pair-windows «Таблица окон на странице
 * пары», mockup `32 Пара · окна`): the price, the turnover, the volume, the share of buys, the open interest and the
 * funding paid, from the same answer as the header. A share of MOEX has no rows of open interest and funding; a snapshot
 * without windows has no table.
 */
export function PairWindows({
  symbol,
  pair,
}: {
  readonly symbol: string;
  readonly pair: MarketPair;
}) {
  const windows = pair.windows ?? [];
  if (windows.length === 0) {
    return <NoData />;
  }

  const share = pair.exchange === 'tinvest';
  const plain = () => 'text-text';
  const rows: readonly WindowRow[] = [
    {
      caption: 'Цена',
      text: (window) => changeText(window.change),
      tone: (window) => signTone(window.change),
    },
    {
      caption: `Оборот, ${share ? currencySign(pair.currency).trim() : '$'}`,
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
    ...(share
      ? []
      : [
          {
            caption: 'OI',
            text: (window: PairWindow) => changeText(window.openInterestChange, 1),
            tone: (window: PairWindow) => signTone(window.openInterestChange),
          },
          {
            caption: 'Фандинг, выплаты',
            text: (window: PairWindow) => fundingSumText(window.fundingSum),
            tone: (window: PairWindow) =>
              fundingSumText(window.fundingSum) === '0' ? 'text-faint' : 'text-warn',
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
              <Th key={window.hours} className="text-right">
                {/* The hours in lower case, as the mockup writes «1 ч»; the captions of a table are upper case. */}
                <span className="normal-case">{`${Number(window.hours)} ч`}</span>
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
                  key={window.hours}
                  className={`text-right font-mono whitespace-nowrap ${row.tone(window)}`}
                >
                  {row.text(window)}
                </Td>
              ))}
            </Tr>
          ))}
        </tbody>
      </Table>
      <p className="text-[11px] text-faint">
        {share
          ? 'Окна скользят поминутно до последней закрытой минуты · оборот и объём — по минутам со сделками'
          : 'Окна скользят поминутно до последней закрытой минуты · фандинг — сумма выплат в окне · OI — от точки на начало окна'}
      </p>
    </section>
  );
}
