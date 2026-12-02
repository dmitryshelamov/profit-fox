import type { Candidate, CandidateAttempt } from '@/api/candidates';
import { momentText, priceWords, signedAmount, signTone } from '@/pages/market/format';
import { zoneLabel } from '@/shared/time';
import { Badge, type BadgeTone } from '@/shared/ui/Badge';
import type { PagedColumn } from '@/shared/ui/PagedTable';

import { exitWords, SideBadge } from './ideaColumns';

/** The words of the decision of the pilot on a group of ideas. */
export const decisionWords: Record<string, string> = {
  pending: 'Ждёт решения',
  admitted: 'Допущена',
  skipped: 'Пропущена',
  duplicate: 'Дубль',
  conflict: 'Конфликт',
  late: 'Опоздала',
};

/** The words and the tone of the state of a row of the journal. */
export const stateWords: Record<string, { text: string; tone: BadgeTone }> = {
  pending: { text: 'Ждёт решения', tone: 'muted' },
  rejected: { text: 'Отклонена', tone: 'warn' },
  waiting: { text: 'Ждёт входа', tone: 'run' },
  open: { text: 'Открыта', tone: 'run' },
  closed: { text: 'Закрыта', tone: 'ok' },
  unfilled: { text: 'Не исполнена', tone: 'warn' },
  insufficient: { text: 'Недостаточно данных', tone: 'err' },
};

const none = (value: number | string | null | undefined): value is null | undefined =>
  value === null || value === undefined;

/** The note that every attempt and position of the pilot is virtual. */
export const virtualNote = 'Все попытки и позиции виртуальные: реальных заявок нет.';

/** The virtual result of a position: three numbers when the data is full, the words for a missing one, never nought. */
export function netTexts(attempt: CandidateAttempt | null | undefined, state: string) {
  if (state === 'insufficient') {
    return { usdt: 'Недостаточно данных', bps: null, r: null };
  }

  if (!attempt || none(attempt.net)) {
    return { usdt: '—', bps: null, r: null };
  }

  return {
    usdt: `${signedAmount(attempt.net)} USDT`,
    bps: none(attempt.netBps) ? 'нет данных' : `${signedAmount(attempt.netBps)} bps`,
    r: none(attempt.netR) ? 'нет данных' : `${signedAmount(attempt.netR)} R`,
  };
}

/** A virtual result in one cell. */
export function NetCell({ candidate }: { readonly candidate: Candidate }) {
  const net = netTexts(candidate.attempt, candidate.state);
  if (net.bps === null) {
    return <span className="text-muted">{net.usdt}</span>;
  }

  return (
    <span className="flex flex-col items-end leading-tight">
      <span className={signTone(candidate.attempt?.net)}>{net.usdt}</span>
      <span className="text-[11px] text-muted">
        {net.bps} · {net.r}
      </span>
    </span>
  );
}

function Dash() {
  return <span className="text-faint">—</span>;
}

const symbol: PagedColumn<Candidate> = {
  key: 'symbol',
  title: 'Пара',
  unsorted: true,
  className: 'font-mono font-semibold',
  cell: (row) => row.symbol,
};
const strategy: PagedColumn<Candidate> = {
  key: 'strategy',
  title: 'Стратегия',
  unsorted: true,
  className: 'font-mono',
  cell: (row) => (
    <span className="flex items-center gap-2">
      <span title={row.strategy} className="max-w-[180px] truncate">
        {row.strategy}
      </span>
      <Badge mono>v{String(row.strategyVersion)}</Badge>
    </span>
  ),
};
const timeframe: PagedColumn<Candidate> = {
  key: 'timeframe',
  title: 'ТФ',
  unsorted: true,
  className: 'font-mono text-muted',
  cell: (row) => row.timeframe,
};
const side: PagedColumn<Candidate> = {
  key: 'side',
  title: 'Сторона',
  unsorted: true,
  cell: (row) => <SideBadge side={row.side} />,
};
const available: PagedColumn<Candidate> = {
  key: 'availableAt',
  title: `Появилась, ${zoneLabel()}`,
  unsorted: true,
  className: 'whitespace-nowrap',
  cell: (row) => momentText(row.availableAt),
};
const decision: PagedColumn<Candidate> = {
  key: 'decision',
  title: 'Решение',
  unsorted: true,
  cellClassName: 'max-w-[280px]',
  cell: (row) => (
    <span className="flex flex-col leading-tight">
      <span>{decisionWords[row.decision] ?? row.decision}</span>
      {(row.reason ?? row.attempt?.reason) && (
        <span className="text-[11px] text-muted">{row.reason ?? row.attempt?.reason}</span>
      )}
    </span>
  ),
};
const group: PagedColumn<Candidate> = {
  key: 'group',
  title: 'Группа',
  unsorted: true,
  cell: (row) => {
    const count = row.related.length;
    if (row.decision === 'duplicate') {
      return <Badge tone="muted">дубль{count > 0 ? ` · ещё ${count}` : ''}</Badge>;
    }

    return count > 0 ? <Badge tone="muted">+{count} связ.</Badge> : <Dash />;
  },
};
const entry: PagedColumn<Candidate> = {
  key: 'entry',
  title: 'Вход',
  unsorted: true,
  numeric: true,
  cell: (row) =>
    none(row.attempt?.entryPrice) ? (
      <Dash />
    ) : (
      <span className="flex flex-col items-end leading-tight">
        <span>{priceWords(row.attempt?.entryPrice)}</span>
        <span className="text-[11px] text-muted">{momentText(row.attempt?.entryExchangeAt)}</span>
      </span>
    ),
};
const exit: PagedColumn<Candidate> = {
  key: 'exit',
  title: 'Выход',
  unsorted: true,
  numeric: true,
  cell: (row) => {
    const attempt = row.attempt;
    if (!attempt || none(attempt.exitReason)) {
      return attempt?.exiting === true ? <span className="text-muted">считается</span> : <Dash />;
    }

    return (
      <span className="flex flex-col items-end leading-tight">
        <span>{none(attempt.exitPrice) ? 'нет данных' : priceWords(attempt.exitPrice)}</span>
        <span className="text-[11px] text-muted">
          {exitWords[attempt.exitReason] ?? attempt.exitReason}
        </span>
      </span>
    );
  },
};
const state: PagedColumn<Candidate> = {
  key: 'state',
  title: 'Состояние',
  unsorted: true,
  cell: (row) => {
    const words = stateWords[row.state] ?? { text: row.state, tone: 'neutral' as const };
    return <Badge tone={words.tone}>{words.text}</Badge>;
  },
};
const net: PagedColumn<Candidate> = {
  key: 'net',
  title: 'Виртуальный итог',
  unsorted: true,
  numeric: true,
  cell: (row) => <NetCell candidate={row} />,
};

/** The columns of the journal of the candidates; the order of the rows is the server's, so no head sorts. */
export const candidateColumns: readonly PagedColumn<Candidate>[] = [
  symbol,
  strategy,
  timeframe,
  side,
  available,
  decision,
  group,
  entry,
  exit,
  state,
  net,
];
