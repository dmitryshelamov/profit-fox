import type { BookWall, PairOrderBook } from '@/api/market';

import { changeText } from '../format';
import {
  ageText,
  bandName,
  bookDigits,
  bookMoney,
  reachText,
  sideTone,
  sideWord,
  stepText,
} from './bookFormat';
import { BookWallViews } from './BookWallViews';

/**
 * How often the page asks the book while «Стакан» is open (spec pair-order-book «Источник книги»); otherwise with the
 * header, every 15 seconds, for the column.
 */
export const bookRefreshMs = 5_000;

type Tiles = NonNullable<PairOrderBook['tiles']>;

/** A tile of the tab (mockup 37): its caption, its value and a quiet line under it. */
function Tile({
  title,
  value,
  tone = 'text-text',
  note,
}: {
  readonly title: string;
  readonly value: string;
  readonly tone?: string;
  readonly note?: string | null;
}) {
  return (
    <div
      role="group"
      aria-label={title}
      className="flex min-w-0 flex-col gap-1.5 rounded-[10px] border border-line bg-panel px-4 py-3"
    >
      <span className="text-[11px] font-semibold text-muted">{title}</span>
      <span aria-label="Значение" className={`font-mono text-[18px] font-bold ${tone}`}>
        {value}
      </span>
      {note !== undefined && note !== null && (
        <span aria-label="Подробно" className="text-[11px] text-faint">
          {note}
        </span>
      )}
    </div>
  );
}

/**
 * The tile of the nearest wall of a side (spec «Плитки перевеса и ближайших стен»): its price, and under it the distance
 * from the price and the size; a dash without a wall of the side.
 */
function NearestTile({
  title,
  wall,
  digits,
}: {
  readonly title: string;
  readonly wall: BookWall | null | undefined;
  readonly digits: number;
}) {
  return wall ? (
    <Tile
      title={title}
      value={Number(wall.price).toFixed(digits)}
      tone={sideTone(wall.side)}
      note={`${changeText(wall.distance, 1)} · ${bookMoney(wall.size)} $`}
    />
  ) : (
    <Tile title={title} value="—" />
  );
}

/** The five tiles of the tab (spec «Плитки перевеса и ближайших стен», «Плитки крупнейшей стены и числа стен»). */
function BookTiles({ tiles, digits }: { readonly tiles: Tiles; readonly digits: number }) {
  const shared = tiles.bidShare !== null && tiles.askShare !== null;
  const largest = tiles.largest;
  const hour =
    tiles.placedLastHour !== null && tiles.cancelledLastHour !== null
      ? `за час поставлено ${Number(tiles.placedLastHour)} · снято ${Number(tiles.cancelledLastHour)}`
      : null;
  return (
    <div className="grid grid-cols-1 gap-3 min-[640px]:grid-cols-2 min-[900px]:grid-cols-5">
      <Tile
        title="Перевес стен, покупка : продажа"
        value={shared ? `${Number(tiles.bidShare)} : ${Number(tiles.askShare)}` : '—'}
        tone={
          shared && Number(tiles.bidShare) !== Number(tiles.askShare)
            ? Number(tiles.bidShare) > Number(tiles.askShare)
              ? 'text-ok'
              : 'text-err'
            : 'text-text'
        }
        note={`${bookMoney(tiles.bidSum)} $ · ${bookMoney(tiles.askSum)} $`}
      />
      <NearestTile title="Ближайшая стена продаж" wall={tiles.nearestAsk} digits={digits} />
      <NearestTile title="Ближайшая стена покупок" wall={tiles.nearestBid} digits={digits} />
      {largest ? (
        <Tile
          title="Крупнейшая стена"
          value={`${bookMoney(largest.size)} $`}
          note={`${sideWord(largest.side)} ${Number(largest.price).toFixed(digits)} · стоит ${ageText(largest.seconds)}`}
        />
      ) : (
        <Tile title="Крупнейшая стена" value="—" />
      )}
      <Tile title="Открытых стен" value={String(Number(tiles.open))} note={hour} />
    </div>
  );
}

/**
 * The band «Глубина стакана» (spec «Полоса «Глубина стакана»», mockup 37): the bids green and the asks red in dollars in
 * each of the four bands, or the reach of the book where it does not reach the band.
 */
function DepthBand({ bands }: { readonly bands: PairOrderBook['bands'] }) {
  return (
    <section
      aria-label="Глубина стакана"
      className="flex flex-wrap items-center gap-x-10 gap-y-2 rounded-[10px] border border-line bg-panel px-4 py-4"
    >
      <h3 className="text-[12px] font-semibold text-muted">Глубина стакана</h3>
      {bands.map((band) => (
        <div
          key={Number(band.percent)}
          role="group"
          aria-label={bandName(band.percent)}
          className="flex items-baseline gap-4 font-mono text-[12px]"
        >
          <span className="font-semibold text-text">{bandName(band.percent)}</span>
          {band.reach !== null ? (
            <span className="font-sans text-faint">книга видна до {reachText(band.reach)}</span>
          ) : (
            <>
              <span aria-label="Покупки" className="text-ok">
                {bookMoney(band.bid)} $
              </span>
              <span aria-label="Продажи" className="text-err">
                {bookMoney(band.ask)} $
              </span>
            </>
          )}
        </div>
      ))}
    </section>
  );
}

/**
 * The table «Стены стакана» (spec «Таблица «Стены стакана»», mockup 37): the open walls from the farthest ask to the
 * farthest bid, each with a bar of its share of the largest, its size, distance and age; the row of the price of the pair
 * between the asks and the bids with the gap between the nearest ones. The choice of the smallest wall stands over it.
 */
function WallTable({
  book,
  step,
  digits,
  onStep,
}: {
  readonly book: PairOrderBook;
  readonly step: number;
  readonly digits: number;
  readonly onStep: (step: number) => void;
}) {
  const asks = book.walls.filter((wall) => wall.side === 'ask');
  const bids = book.walls.filter((wall) => wall.side === 'bid');
  const largest = Math.max(0, ...book.walls.map((wall) => Number(wall.size)));
  const row = (wall: BookWall) => (
    <tr key={`${wall.side}:${wall.price}`} className="text-[12px]">
      <td className="relative py-1.5 pl-1.5 font-mono">
        <span
          data-testid="wall-bar"
          aria-hidden="true"
          className={`absolute inset-y-0.5 left-0 rounded-[3px] ${wall.side === 'bid' ? 'bg-ok/20' : 'bg-err/20'}`}
          style={{ width: `${largest > 0 ? (Number(wall.size) / largest) * 100 : 0}%` }}
        />
        <span className="relative">{Number(wall.price).toFixed(digits)}</span>
      </td>
      <td className="py-1.5 text-right font-mono">{bookMoney(wall.size)}</td>
      <td className={`py-1.5 text-right font-mono ${sideTone(wall.side)}`}>
        {changeText(wall.distance, 1)}
      </td>
      <td className="py-1.5 text-right font-mono text-muted">{ageText(wall.seconds)}</td>
    </tr>
  );
  return (
    <section className="flex flex-col gap-2 rounded-[10px] border border-line bg-panel px-4 py-3.5">
      <div className="flex items-center justify-between gap-3">
        <h3 className="text-[13px] font-bold">Стены стакана</h3>
        <select
          aria-label="Наименьший размер стены"
          className="rounded-md border border-line bg-panel-2 px-2 py-1 text-[12px]"
          // The step chosen, not that of the answer: the choice shows while the book of the step is read (review of
          // groups 1–2).
          value={step}
          onChange={(event) => onStep(Number(event.target.value))}
        >
          {book.steps.map((step) => (
            <option key={Number(step.multiplier)} value={Number(step.multiplier)}>
              {`≥ ${stepText(step.size)} $`}
            </option>
          ))}
        </select>
      </div>
      <table aria-label="Стены стакана" className="w-full">
        <thead>
          <tr className="text-left text-[11px] text-muted">
            <th className="py-1.5 font-normal">Цена</th>
            <th className="py-1.5 text-right font-normal">Размер, $</th>
            <th className="py-1.5 text-right font-normal">От цены</th>
            <th className="py-1.5 text-right font-normal">Стоит</th>
          </tr>
        </thead>
        <tbody>
          {asks.map(row)}
          <tr className="bg-panel-2 text-[12px]">
            <td className="rounded-l-md py-1.5 pl-1.5 font-mono font-semibold">
              {/* The mid with its own digits, at least those of the walls (review of groups 1–2). */}
              {`цена ${Number(book.mid).toFixed(Math.max(digits, bookDigits([book.mid ?? 0])))}`}
            </td>
            <td
              colSpan={3}
              className="rounded-r-md py-1.5 pr-1.5 text-right text-[11px] text-muted"
            >
              {book.gap === null ? '' : `между стенами ${(Number(book.gap) * 100).toFixed(1)} %`}
            </td>
          </tr>
          {bids.map(row)}
        </tbody>
      </table>
      {book.walls.length === 0 && <p className="text-[12px] text-muted">Стен такого размера нет</p>}
    </section>
  );
}

/**
 * The tab «Стакан» of a pair (change add-pair-order-book, spec pair-order-book, mockup 37): the tiles, the band of the
 * depth, and the table of the open walls with the choice of the smallest wall; the numbers come counted from the server.
 * A book that failed or is not collected is «Стакан сейчас не читается», asked again with the next read; before the
 * threshold of the pair is known only the depth is shown.
 */
/** The buttons «На графике» of the tab (spec pair-order-book «Кнопки «На графике»»): the items of the set they put on. */
export interface BookPictures {
  readonly walls: boolean;
  readonly map: boolean;
  readonly mapReady: boolean;
  readonly onWalls: () => void;
  readonly onMap: () => void;
}

export function PairBook({
  pictures,
  symbol,
  step,
  book,
  failed,
  onStep,
}: {
  readonly pictures: BookPictures;
  readonly symbol: string;
  /** The multiplier of the step chosen. */
  readonly step: number;
  /** The answer of the book of the step chosen, until it answers undefined. */
  readonly book: PairOrderBook | undefined;
  /** Whether the last read failed: nothing of before is shown. */
  readonly failed: boolean;
  readonly onStep: (step: number) => void;
}) {
  if (failed || (book !== undefined && book.time === null)) {
    return <p className="text-[12px] text-muted">Стакан сейчас не читается</p>;
  }

  if (book === undefined) {
    return (
      <p role="status" className="text-[12px] text-muted">
        Стакан загружается…
      </p>
    );
  }

  const digits = bookDigits([
    ...book.walls.map((wall) => wall.price),
    ...(book.tiles?.largest ? [book.tiles.largest.price] : []),
  ]);
  return (
    <div className="flex flex-col gap-4">
      {book.tiles !== null && <BookTiles tiles={book.tiles} digits={digits} />}
      <DepthBand bands={book.bands} />
      {book.tiles === null ? (
        <p className="text-[12px] text-muted">Стены появятся в течение минуты</p>
      ) : (
        <div className="grid grid-cols-1 gap-4 min-[1200px]:grid-cols-[400px_minmax(0,1fr)]">
          <WallTable book={book} step={step} digits={digits} onStep={onStep} />
          <BookWallViews symbol={symbol} step={step} book={book} pictures={pictures} />
        </div>
      )}
    </div>
  );
}
