import type { Idea, IdeaSummary } from '@/api/ideas';
import { scoreText, scoreTone } from '@/api/scoring';
import {
  changeText,
  dayClockText,
  leftText,
  momentText,
  priceIn,
  signedAmount,
  signedMoney,
  signTone,
  tradingLeftText,
} from '@/pages/market/format';
import { TradeCell } from '@/pages/trades/TradeCell';
import { zoneLabel } from '@/shared/time';
import { Badge } from '@/shared/ui/Badge';
import type { PagedColumn } from '@/shared/ui/PagedTable';

import { LabelBadges } from './LabelBadges';

/** The words of the reason an idea closed. */
export const exitWords: Record<string, string> = {
  stop: 'по стопу',
  target: 'по цели',
  time: 'по сроку',
};

const exitTone: Record<string, string> = {
  stop: 'text-err',
  target: 'text-ok',
  time: 'text-muted',
};

export function SideBadge({ side }: { readonly side: string }) {
  return <Badge tone={side === 'short' ? 'err' : 'ok'}>{side === 'short' ? 'шорт' : 'лонг'}</Badge>;
}

// The name stays on one line (task 19.15): a long one is cut with an ellipsis and has the whole name as a hint; the
// version beside it is never cut.
function Strategy({ name, version }: { readonly name: string; readonly version: number | string }) {
  return (
    <span className="flex min-w-0 items-center gap-2 font-mono">
      <span title={name} className="max-w-[200px] min-w-0 truncate">
        {name}
      </span>
      <Badge mono>v{String(version)}</Badge>
    </span>
  );
}

// The longest symbols («1000000BABYDOGEUSDT») are cut with an ellipsis and have the whole as a hint: with them the table of
// the open ideas is wider than its frame even with the column of the strategy as narrow as its head (task 20.8).
const symbol: PagedColumn<Idea> = {
  key: 'symbol',
  title: 'Пара',
  text: true,
  className: 'font-mono font-semibold',
  cell: (idea) => (
    <span title={idea.symbol} className="block max-w-[120px] truncate">
      {idea.symbol}
    </span>
  ),
};
// The column of the strategy gives way when the table is wider than its frame (task 20.8): its cells take what the other
// columns leave and count for nothing in the width of the table, the name cut with its ellipsis; the head keeps it no
// narrower than its title.
const strategy: PagedColumn<Idea> = {
  key: 'strategy',
  title: 'Стратегия',
  text: true,
  cellClassName: 'w-full max-w-0',
  cell: (idea) => <Strategy name={idea.strategy} version={idea.version} />,
};
/**
 * The least width of the cells of the strategy in the tables of «Идеи» (task 21.3): its padding, 14 characters of the
 * mono font of the name, the gap and the badge of a version of up to two digits — names with a common start differ.
 */
export const strategyLeast = 'font-mono min-w-[calc(14ch+1.25rem+0.5rem+2.25rem)]';
// In the tables of «Идеи» the column of the strategy still takes what the others leave, but no less than `strategyLeast`:
// the room comes from the labels, of which a row shows one and «+N» there (task 21.3).
const ideasStrategy: PagedColumn<Idea> = {
  ...strategy,
  cellClassName: `${strategy.cellClassName} ${strategyLeast}`,
};
const timeframe: PagedColumn<Idea> = {
  key: 'timeframe',
  title: 'ТФ',
  className: 'font-mono text-muted',
  cell: (idea) => idea.timeframe,
};
const side: PagedColumn<Idea> = {
  key: 'side',
  title: 'Сторона',
  text: true,
  cell: (idea) => <SideBadge side={idea.side} />,
};
const labels: PagedColumn<Idea> = {
  key: 'labels',
  title: 'Метки',
  text: true,
  cell: (idea) => <LabelBadges labels={idea.labels} side={idea.side} />,
};
/**
 * The score of an idea by the weights now (change add-idea-score, spec idea-score «Балл в разделе «Идеи»»): its sign and
 * number, green above nought, red below, grey at nought.
 */
const score: PagedColumn<Idea> = {
  key: 'score',
  title: 'Балл',
  numeric: true,
  cell: (idea) => <span className={scoreTone(idea.score)}>{scoreText(idea.score)}</span>,
};
/** How many labels a row of the tables of «Идеи» shows before «+N»: the room goes to the name of the strategy (task 21.3). */
export const shownLabelsOfIdeas = 1;
const fewLabels: PagedColumn<Idea> = {
  ...labels,
  cell: (idea) => <LabelBadges labels={idea.labels} most={shownLabelsOfIdeas} side={idea.side} />,
};
const price = (key: 'stop' | 'target', title: string, tone: string): PagedColumn<Idea> => ({
  key,
  title,
  numeric: true,
  cell: (idea) =>
    idea[key] === null || idea[key] === undefined ? (
      <span className="text-faint">—</span>
    ) : (
      <span className={tone}>{priceIn(idea[key], idea.currency)}</span>
    ),
});
const entry: PagedColumn<Idea> = {
  key: 'entry',
  title: 'Вход',
  numeric: true,
  cell: (idea) => priceIn(idea.entry, idea.currency),
};

const ofShare = (idea: Idea) => idea.exchange === 'tinvest';

/**
 * What is left of the term of an open idea, from now; of a share (change add-moex-ideas) — the trading time the API
 * counts, with the end of the term when it is known.
 */
export function leftOf(idea: Idea, now = Date.now()): string {
  if (!ofShare(idea)) {
    return leftText(Number(idea.until) - now);
  }

  const left =
    idea.left === null || idea.left === undefined ? '—' : tradingLeftText(Number(idea.left));
  return idea.until === null || idea.until === undefined
    ? left
    : `${left} · до ${dayClockText(Number(idea.until))}`;
}

/** The time left of an open idea with the mark «торги закрыты» of a share out of its session. */
function LeftCell({ idea }: { readonly idea: Idea }) {
  return (
    <span className="font-sans">
      {leftOf(idea)}
      {idea.tradingClosed === true && <TradingClosed />}
    </span>
  );
}

function TradingClosed() {
  return <span className="ml-2 text-faint">торги закрыты</span>;
}

/**
 * The result of an idea: «сейчас» while it is open, the outcome once closed; a closed idea of a share adds its sum in
 * roubles with the sign of the currency.
 */
export function resultOf(idea: Idea) {
  const value = idea.state === 'open' ? idea.now : idea.result;
  return (
    <>
      <span className={signTone(value)}>{changeText(value)}</span>
      {idea.state !== 'open' && ofShare(idea) && idea.resultRub != null && (
        <span className={`ml-2 ${signTone(idea.resultRub)}`}>
          {signedMoney(idea.resultRub, idea.currency)}
        </span>
      )}
    </>
  );
}

/** The state of the trade of the idea or «Войти» (change take-idea-trades, spec idea-trades «Кнопка „Войти“ у идеи»). */
const trade: PagedColumn<Idea> = {
  key: 'trade',
  title: 'Сделка',
  unsorted: true,
  className: 'pl-6',
  cell: (idea) => <TradeCell idea={idea} />,
};

/** The columns of the open ideas (spec strategy-ideas «Раздел «Идеи»»). */
export const openColumns: readonly PagedColumn<Idea>[] = [
  symbol,
  ideasStrategy,
  timeframe,
  side,
  fewLabels,
  score,
  {
    key: 'moment',
    title: `Появилась, ${zoneLabel()}`,
    numeric: true,
    cell: (idea) => momentText(idea.moment),
  },
  entry,
  price('stop', 'Стоп', 'text-err'),
  price('target', 'Цель', 'text-ok'),
  {
    key: 'left',
    title: 'Осталось',
    numeric: true,
    cell: (idea) => <LeftCell idea={idea} />,
  },
  { key: 'now', title: 'Сейчас', numeric: true, cell: resultOf },
  trade,
];

/** The columns of the closed ideas of the journal. */
export const closedColumns: readonly PagedColumn<Idea>[] = [
  symbol,
  ideasStrategy,
  timeframe,
  side,
  fewLabels,
  score,
  {
    key: 'moment',
    title: `Вход, ${zoneLabel()}`,
    numeric: true,
    cell: (idea) => momentText(idea.entryTime ?? idea.moment),
  },
  {
    key: 'exitTime',
    title: `Выход, ${zoneLabel()}`,
    numeric: true,
    cell: (idea) => momentText(idea.exitTime),
  },
  {
    key: 'exitReason',
    title: 'Чем закрыта',
    text: true,
    className: 'pl-10',
    cell: (idea) => (
      <span className={exitTone[idea.exitReason ?? ''] ?? 'text-muted'}>
        {exitWords[idea.exitReason ?? ''] ?? '—'}
      </span>
    ),
  },
  { key: 'result', title: 'Итог', numeric: true, cell: resultOf },
];

/** The columns of the ideas of a pair: open and closed together (spec market-overview «Идеи пары»). */
export const pairColumns: readonly PagedColumn<Idea>[] = [
  strategy,
  timeframe,
  side,
  labels,
  score,
  {
    key: 'moment',
    title: `Вход, ${zoneLabel()}`,
    numeric: true,
    cell: (idea) => momentText(idea.entryTime ?? idea.moment),
  },
  entry,
  price('stop', 'Стоп', 'text-err'),
  price('target', 'Цель', 'text-ok'),
  {
    key: 'exitTime',
    title: 'Выход',
    numeric: true,
    cell: (idea) =>
      idea.state === 'open' ? (
        <span className="font-sans text-run">
          открыта · {leftOf(idea)}
          {idea.tradingClosed === true && <TradingClosed />}
        </span>
      ) : idea.state === 'excluded' ? (
        <span className="font-sans text-faint">исключена</span>
      ) : (
        momentText(idea.exitTime)
      ),
  },
  {
    key: 'exitReason',
    title: 'Чем закрыта',
    text: true,
    className: 'pl-8',
    cell: (idea) => (
      <span className={exitTone[idea.exitReason ?? ''] ?? 'text-faint'}>
        {exitWords[idea.exitReason ?? ''] ?? '—'}
      </span>
    ),
  },
  { key: 'result', title: 'Итог', numeric: true, cell: resultOf },
  trade,
];

/** The columns of the summary of the journal. */
export const summaryColumns: readonly PagedColumn<IdeaSummary>[] = [
  {
    key: 'strategy',
    title: 'Стратегия',
    text: true,
    cell: (row) => <Strategy name={row.strategy} version={row.version} />,
  },
  {
    key: 'timeframe',
    title: 'ТФ',
    className: 'font-mono text-muted',
    cell: (row) => (row.exchange === 'tinvest' ? `${row.timeframe} · MOEX` : row.timeframe),
  },
  { key: 'ideas', title: 'Идей', numeric: true, cell: (row) => String(row.ideas) },
  {
    key: 'wins',
    title: 'Прибыльных',
    numeric: true,
    cell: (row) => `${Math.round(Number(row.wins) * 100)} %`,
  },
  {
    key: 'mean',
    title: 'Средний итог',
    numeric: true,
    cell: (row) => <span className={signTone(row.mean)}>{changeText(row.mean)}</span>,
  },
  {
    key: 'sum',
    title: 'Сумма',
    numeric: true,
    cell: (row) =>
      row.exchange === 'tinvest' ? (
        <span className={signTone(row.sumRub)}>{signedMoney(row.sumRub, 'RUB')}</span>
      ) : (
        <span className={signTone(row.sum)}>{signedAmount(row.sum)}</span>
      ),
  },
];
