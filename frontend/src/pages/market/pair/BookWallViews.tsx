import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';

import { type BookWall, getPairBookWalls, type PairOrderBook } from '@/api/market';

import { changeText } from '../format';
import { marketRefreshMs } from '../MarketPage';
import {
  bookDigits,
  bookMoney,
  lostHint,
  sideTone,
  sideWord,
  stoodText,
  wallStatusWords,
} from './bookFormat';
import { Toggle } from './OnChartRow';
import type { BookPictures } from './PairBook';

type View = 'open' | 'history';

/** A row of a wall (mockup 37): side, price, distance, placed, remaining, filled, how long it stood and its status. */
function WallRow({ wall, digits }: { readonly wall: BookWall; readonly digits: number }) {
  const [word, tone] = wallStatusWords[wall.status] ?? [wall.status, 'text-muted'];
  return (
    <tr className="border-t border-line/60 text-[12px]">
      <td className={`py-2 font-semibold ${sideTone(wall.side)}`}>{sideWord(wall.side)}</td>
      <td className="py-2 font-mono">{Number(wall.price).toFixed(digits)}</td>
      <td className={`py-2 text-right font-mono ${sideTone(wall.side)}`}>
        {changeText(wall.distance, 1)}
      </td>
      <td className="py-2 text-right font-mono">{bookMoney(wall.placedUsd)}</td>
      <td className="py-2 text-right font-mono">{bookMoney(wall.remainingUsd)}</td>
      <td className="py-2 text-right font-mono">{bookMoney(wall.filledUsd)}</td>
      <td className="py-2 text-right font-mono">{stoodText(wall.seconds)}</td>
      <td className={`py-2 text-right text-[11px] font-semibold ${tone}`}>
        <span title={wall.status === 'lost' ? lostHint : undefined}>{word}</span>
      </td>
    </tr>
  );
}

function WallList({ walls }: { readonly walls: readonly BookWall[] }) {
  const digits = bookDigits(walls.map((wall) => wall.price));
  return (
    <table aria-label="Открытые / История" className="w-full">
      <thead>
        <tr className="text-left text-[11px] text-muted">
          <th className="py-1.5 font-normal">Сторона</th>
          <th className="py-1.5 font-normal">Цена</th>
          <th className="py-1.5 text-right font-normal">От цены</th>
          <th className="py-1.5 text-right font-normal">Было, $</th>
          <th className="py-1.5 text-right font-normal">Осталось, $</th>
          <th className="py-1.5 text-right font-normal">Исполнено, $</th>
          <th className="py-1.5 text-right font-normal">Простояла</th>
          <th className="py-1.5 text-right font-normal">Статус</th>
        </tr>
      </thead>
      <tbody>
        {walls.map((wall) => (
          <WallRow
            key={`${wall.side}:${wall.price}:${wall.startedAt}`}
            wall={wall}
            digits={digits}
          />
        ))}
      </tbody>
    </table>
  );
}

/**
 * The table «Открытые / История» of the tab «Стакан» (spec pair-order-book «Таблица «Открытые / История»», mockup 37): the
 * open walls of the book from the largest, or the history of 90 days from the latest start, 50 a page; the switch tells
 * how many walls are open and how many stood in the last 24 hours. Both are of the step chosen; the history is asked
 * with the header, every 15 seconds.
 */
export function BookWallViews({
  symbol,
  step,
  book,
  pictures,
}: {
  readonly symbol: string;
  readonly step: number;
  readonly book: PairOrderBook;
  /** The buttons «На графике» of the tab (spec pair-order-book «Кнопки «На графике»»). */
  readonly pictures: BookPictures;
}) {
  const [view, setView] = useState<View>('open');
  // The cursors of the pages opened, the first page none (second review, finding J): «Назад» goes back one; the pages go
  // back to the first when the step changes.
  const [paging, setPaging] = useState<{ step: number; cursors: readonly (string | null)[] }>({
    step,
    cursors: [null],
  });
  const cursors = paging.step === step ? paging.cursors : [null];
  const page = cursors.length;
  const after = cursors.at(-1) ?? null;
  const history = useQuery({
    queryKey: ['pair-book-walls', symbol, step, after],
    queryFn: () => getPairBookWalls(symbol, step, after),
    refetchInterval: marketRefreshMs,
    placeholderData: keepPreviousData,
  });
  const answer = history.isError ? undefined : history.data;
  const open = [...book.walls].sort((left, right) => Number(right.size) - Number(left.size));
  const views: readonly (readonly [View, string])[] = [
    ['open', `Открытые ${Number(book.tiles?.open ?? book.walls.length)}`],
    [
      'history',
      answer === undefined
        ? 'История'
        : `История ${Number(answer.lastDay)}${answer.lastDayMore ? '+' : ''}`,
    ],
  ];
  const ended = answer?.items.some((wall) => wall.endedAt !== null) ?? false;
  // While the page asked is read the table keeps the page before (third review, finding N): its cursor is not that of the
  // page shown, so «Дальше» and «Назад» wait for the answer.
  const reading = history.isPlaceholderData;
  return (
    <section className="flex min-w-0 flex-col gap-2 rounded-[10px] border border-line bg-panel px-4 py-3.5">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div
          role="group"
          aria-label="Вид стен"
          className="flex w-fit gap-1 rounded-md bg-panel-2 p-1"
        >
          {views.map(([value, label]) => (
            <button
              key={value}
              type="button"
              aria-pressed={view === value}
              className={`rounded px-3 py-1 text-[12px] ${view === value ? 'bg-panel text-text' : 'text-muted hover:text-text'}`}
              onClick={() => setView(value)}
            >
              {label}
            </button>
          ))}
        </div>
        <div
          role="group"
          aria-label="Стакан на графике"
          className="flex items-center gap-2 text-[12px]"
        >
          <span className="text-muted">На графике</span>
          <Toggle label="Стены" on={pictures.walls} onClick={pictures.onWalls} />
          <Toggle
            label="Карта стакана"
            on={pictures.map}
            disabled={!pictures.mapReady}
            onClick={pictures.onMap}
          />
        </div>
      </div>
      {view === 'open' ? (
        <WallList walls={open} />
      ) : answer === undefined ? (
        <p className="text-[12px] text-muted">
          {history.isError ? 'История стен сейчас не читается' : 'История загружается…'}
        </p>
      ) : page === 1 && !ended && answer.next === null ? (
        <p className="text-[12px] text-muted">История копится с начала сбора книги</p>
      ) : (
        <>
          <WallList walls={answer.items} />
          <div className="flex items-center justify-end gap-3 text-[12px] text-muted">
            <button
              type="button"
              className="hover:text-text disabled:opacity-40"
              disabled={reading || page === 1}
              onClick={() => setPaging({ step, cursors: cursors.slice(0, -1) })}
            >
              Назад
            </button>
            <span>{`Страница ${page}`}</span>
            <button
              type="button"
              className="hover:text-text disabled:opacity-40"
              disabled={reading || answer.next === null}
              onClick={() =>
                !reading &&
                answer.next !== null &&
                setPaging({ step, cursors: [...cursors, answer.next] })
              }
            >
              Дальше
            </button>
          </div>
        </>
      )}
      {view === 'history' && (
        <p className="text-[11px] text-faint">
          Снятая стена, которую почти не исполнили, — признак ложной заявки
        </p>
      )}
    </section>
  );
}
