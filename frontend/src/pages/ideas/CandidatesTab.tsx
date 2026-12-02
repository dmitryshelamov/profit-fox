import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useMemo, useState } from 'react';

import {
  type Candidate,
  type CandidateChoices,
  type CandidateFunnel,
  listCandidates,
  summarizeCandidates,
} from '@/api/candidates';
import { momentText, signedAmount, signTone } from '@/pages/market/format';
import { timeframes } from '@/preview/preview';
import { PagedTable } from '@/shared/ui/PagedTable';
import { Pager } from '@/shared/ui/Pager';
import { SelectField } from '@/shared/ui/SelectField';
import { Table, Td, Th } from '@/shared/ui/Table';
import { useListSettings } from '@/shared/ui/useListSettings';
import { useStoredState } from '@/shared/ui/useStoredState';

import {
  booksColumn,
  CandidateBooks,
  candidateColumns,
  hasBooks,
  stateWords,
  virtualNote,
} from './candidateColumns';
import { SideBadge } from './ideaColumns';

/** How often the journal and the summary of the candidates are read again, as the other lists of «Идеи». */
const refreshMs = 15_000;

/** The choices of the tab as the browser keeps them: the period in days (0 for all time) and the cuts of the journal. */
export interface CandidateTabChoices {
  readonly period: number;
  readonly version?: string;
  readonly side?: string;
  readonly state?: string;
  readonly timeframe?: string;
}

const periods = [
  { days: 1, words: 'За сутки' },
  { days: 7, words: 'За 7 дней' },
  { days: 30, words: 'За 30 дней' },
  { days: 0, words: 'За всё время' },
] as const;

const dayMs = 86_400_000;

function storedChoices(stored: unknown): CandidateTabChoices | undefined {
  if (typeof stored !== 'object' || stored === null || Array.isArray(stored)) {
    return undefined;
  }

  const kept = stored as Record<string, unknown>;
  const text = (name: string) =>
    typeof kept[name] === 'string' ? (kept[name] as string) : undefined;
  const period = periods.find((one) => one.days === kept.period)?.days ?? 7;
  return {
    period,
    version: text('version'),
    side: text('side'),
    state: text('state'),
    timeframe: text('timeframe'),
  };
}

const num = (value: number | string | null | undefined) => Number(value ?? 0);
const percent = (value: number | string | null | undefined) =>
  value === null || value === undefined ? '—' : `${(Number(value) * 100).toFixed(1)} %`;
const money = (value: number | string | null | undefined) =>
  value === null || value === undefined ? '—' : `${signedAmount(value)} USDT`;
const bps = (value: number | string | null | undefined) =>
  value === null || value === undefined ? '—' : `${signedAmount(value)} bps`;
const rate = (value: number | string | null | undefined) =>
  value === null || value === undefined ? '—' : `${signedAmount(value)} R`;

/**
 * «Кандидаты» (change add-idea-candidate-shadow): the journal of the pilot that decides, on the quotes of the exchange,
 * which ideas a virtual portfolio would take, with the funnel and the cuts of the summary. A row of an attempt unfolds to
 * the trade of its trigger and its books of the decision, the entry and the exit (change use-live-book-in-candidate-pilot).
 * Every attempt and every position is virtual; no order goes to an exchange.
 */
export function CandidatesTab({
  page,
  onPage,
}: {
  readonly page: number;
  readonly onPage: (page: number) => void;
}) {
  const navigate = useNavigate();
  const [choices, setChoices] = useStoredState<CandidateTabChoices>(
    'profit-fox.choices.ideas-candidates',
    { period: 7 },
    storedChoices,
  );
  const list = useListSettings('ideas-candidates', { field: 'availableAt', descending: true });
  const [unfolded, setUnfolded] = useState<string | null>(null);
  const columns = useMemo(
    () => [
      ...candidateColumns,
      booksColumn(unfolded, (ideaId) => setUnfolded((now) => (now === ideaId ? null : ideaId))),
    ],
    [unfolded],
  );
  // The start of the period moves by whole minutes, so the request does not change on every render.
  const minute = Math.floor(Date.now() / 60_000) * 60_000;
  const query: CandidateChoices = {
    ...(choices.period > 0 ? { from: minute - choices.period * dayMs } : {}),
    version: choices.version,
    side: choices.side,
    timeframe: choices.timeframe,
  };
  const summary = useQuery({
    queryKey: ['candidates', 'summary', query],
    queryFn: () => summarizeCandidates(query),
    placeholderData: keepPreviousData,
    refetchInterval: refreshMs,
  });
  const journal = useQuery({
    queryKey: ['candidates', 'list', query, choices.state, page, list.pageSize],
    queryFn: () =>
      listCandidates({ page, pageSize: list.pageSize }, { ...query, state: choices.state }),
    placeholderData: keepPreviousData,
    refetchInterval: refreshMs,
  });
  const set = (change: Partial<CandidateTabChoices>) => {
    setChoices({ ...choices, ...change });
    onPage(1);
  };
  const open = (row: Candidate) =>
    void navigate({
      to: '/market/$symbol',
      params: { symbol: row.symbol },
      search: { timeframe: row.timeframe, idea: row.ideaId },
    });
  const data = summary.data;
  const empty = journal.data !== undefined && Number(journal.data.total) === 0;
  const problem = summary.error ?? journal.error;

  return (
    <>
      {data && <PilotStatus pilot={data.pilot} />}
      <p className="text-muted">{virtualNote}</p>
      <div className="flex flex-wrap items-center gap-3">
        <SelectField
          aria-label="Период"
          className="w-[150px]"
          value={choices.period}
          onChange={(event) => set({ period: Number(event.target.value) })}
        >
          {periods.map((one) => (
            <option key={one.days} value={one.days}>
              {one.words}
            </option>
          ))}
        </SelectField>
        <SelectField
          aria-label="Версия правила"
          className="w-[170px]"
          value={choices.version ?? ''}
          onChange={(event) => set({ version: event.target.value || undefined })}
        >
          <option value="">Версия: все</option>
          {(data?.versions ?? []).map((version) => (
            <option key={version} value={version}>
              {version}
            </option>
          ))}
        </SelectField>
        <SelectField
          aria-label="Таймфрейм"
          className="w-[100px]"
          value={choices.timeframe ?? ''}
          onChange={(event) => set({ timeframe: event.target.value || undefined })}
        >
          <option value="">ТФ: все</option>
          {timeframes.map((timeframe) => (
            <option key={timeframe} value={timeframe}>
              {timeframe}
            </option>
          ))}
        </SelectField>
        <SelectField
          aria-label="Сторона"
          className="w-[130px]"
          value={choices.side ?? ''}
          onChange={(event) => set({ side: event.target.value || undefined })}
        >
          <option value="">Сторона: все</option>
          <option value="long">лонг</option>
          <option value="short">шорт</option>
        </SelectField>
        <SelectField
          aria-label="Состояние"
          className="w-[190px]"
          value={choices.state ?? ''}
          onChange={(event) => set({ state: event.target.value || undefined })}
        >
          <option value="">Состояние: все</option>
          {Object.entries(stateWords).map(([value, words]) => (
            <option key={value} value={value}>
              {words.text}
            </option>
          ))}
        </SelectField>
        {journal.data && (
          <span className="ml-auto text-muted">{Number(journal.data.total)} кандидатов</span>
        )}
      </div>
      {problem && (
        <p role="alert" className="text-err">
          {problem.message}
        </p>
      )}
      {data && !empty && <Funnel funnel={data.funnel} reasons={data.reasons} />}
      {data && !empty && data.byVersion.length > 0 && (
        <FunnelTable
          label="По версиям правила"
          first="Версия правила"
          rows={data.byVersion.map((row) => ({
            key: row.version,
            name: <span className="font-mono">{row.version}</span>,
            funnel: row.funnel,
          }))}
        />
      )}
      {data && !empty && data.rows.length > 0 && (
        <FunnelTable
          label="По связкам"
          first="Стратегия · ТФ · сторона"
          rows={data.rows.map((row) => ({
            key: `${row.strategyId}:${row.strategyVersion}:${row.timeframe}:${row.side}`,
            name: (
              <span className="flex items-center gap-2 font-mono">
                {row.strategy} v{String(row.strategyVersion)} · {row.timeframe}
                <SideBadge side={row.side} />
              </span>
            ),
            funnel: row.funnel,
          }))}
        />
      )}
      {empty && data && (
        <div
          role="status"
          className="rounded-[10px] border border-dashed border-line bg-panel px-6 py-10 text-center text-muted"
        >
          {data.pilot.enabled
            ? 'Сбор идёт, но кандидатов за выбранный период ещё нет.'
            : 'Журнал пуст: сбор выключен, кандидаты не записываются.'}
        </div>
      )}
      {journal.data && !empty && (
        <>
          <PagedTable
            label="Журнал кандидатов (виртуальные)"
            columns={columns}
            dense
            rows={journal.data.items}
            sort={list.sort}
            rowKey={(row) => row.ideaId}
            rowLabel={(row) => `${row.symbol} ${row.strategy} ${row.timeframe}`}
            onSort={() => undefined}
            onOpen={open}
            detail={(row) =>
              unfolded === row.ideaId && hasBooks(row.attempt) ? (
                <CandidateBooks attempt={row.attempt} />
              ) : null
            }
          />
          <Pager
            total={Number(journal.data.total)}
            page={page}
            pageSize={list.pageSize}
            onPage={onPage}
            onPageSize={(size) => {
              list.setPageSize(size);
              onPage(1);
            }}
          />
        </>
      )}
    </>
  );
}

function PilotStatus({
  pilot,
}: {
  readonly pilot: {
    enabled: boolean;
    live: boolean;
    worker: string | null;
    version: string | null;
    reportedAt: number | string | null;
  };
}) {
  if (!pilot.enabled) {
    return (
      <p
        role="status"
        aria-label="Сбор кандидатов"
        className="rounded-md border border-line bg-panel px-4 py-2.5 text-muted"
      >
        Сбор выключен. Его включает настройка Worker «Candidates:Enabled»; пока она выключена, новые
        кандидаты не записываются.
      </p>
    );
  }

  if (!pilot.live) {
    return (
      <p
        role="status"
        aria-label="Сбор кандидатов"
        className="rounded-md border border-warn/40 bg-warn-bg px-4 py-2.5 text-warn"
      >
        Сбор включён, но его никто не ведёт: ни один Worker не держит аренду
        {pilot.worker ? ` (последним был ${pilot.worker})` : ''}.
      </p>
    );
  }

  return (
    <p
      role="status"
      aria-label="Сбор кандидатов"
      className="rounded-md border border-ok/40 bg-ok-bg px-4 py-2.5 text-ok"
    >
      Сбор идёт, версия {pilot.version ?? '—'}
      {pilot.worker ? `, Worker ${pilot.worker}` : ''}
      {pilot.reportedAt !== null ? `, отчёт ${momentText(pilot.reportedAt)}` : ''}.
    </p>
  );
}

function Stat({
  title,
  value,
  hint,
  tone = '',
}: {
  readonly title: string;
  readonly value: string;
  readonly hint?: string;
  readonly tone?: string;
}) {
  return (
    <div className="flex min-w-[180px] flex-1 flex-col gap-1 rounded-[10px] border border-line bg-panel px-4 py-3">
      <span className="text-[11px] font-semibold text-muted uppercase">{title}</span>
      <span className={`font-mono text-[18px] font-semibold ${tone}`}>{value}</span>
      {hint && <span className="text-[12px] text-muted">{hint}</span>}
    </div>
  );
}

/** The funnel with its denominators: every step says out of how many it counts. */
function Funnel({
  funnel,
  reasons,
}: {
  readonly funnel: CandidateFunnel;
  readonly reasons: readonly { code: string; reason: string; count: number | string }[];
}) {
  const closed = num(funnel.closed);
  return (
    <section aria-label="Воронка" className="flex flex-col gap-3">
      <div className="flex flex-wrap gap-3">
        <Stat
          title="Идеи → группы"
          value={`${num(funnel.ideas)} → ${num(funnel.groups)}`}
          hint={`Получено идей ${num(funnel.ideas)}, из них групп ${num(funnel.groups)}; дублей ${num(funnel.duplicates)}, конфликтов ${num(funnel.conflicts)}, опоздавших ${num(funnel.late)}`}
        />
        <Stat
          title="Допущено"
          value={`${num(funnel.admitted)} из ${num(funnel.groups)}`}
          hint={`Допущено ${num(funnel.admitted)} из ${num(funnel.groups)} групп; пропущено ${num(funnel.skipped)}, ждут решения ${num(funnel.pending)}`}
        />
        <Stat
          title="Исполнено"
          value={`${num(funnel.filled)} из ${num(funnel.admitted)}`}
          hint={`Исполнено ${num(funnel.filled)} из ${num(funnel.admitted)} допусков, доля ${percent(funnel.fillRate)}; не исполнено ${num(funnel.unfilled)}, ждут входа ${num(funnel.waiting)}`}
        />
        <Stat
          title="Закрыто с полными данными"
          value={`${closed} из ${num(funnel.filled)}`}
          hint={`Открыто ${num(funnel.open)}; недостаточно данных ${num(funnel.insufficient)} (в итог не входят)`}
        />
      </div>
      <div className="flex flex-wrap gap-3">
        <Stat
          title="Средний итог (виртуально)"
          value={money(funnel.meanNet)}
          tone={signTone(funnel.meanNet)}
          hint={`по ${closed} завершённым позициям с полными данными: ${bps(funnel.meanNetBps)}, ${rate(funnel.meanNetR)}; прибыльных ${num(funnel.wins)} из ${closed}`}
        />
        <Stat
          title="Сумма итогов"
          value={money(funnel.sumNet)}
          tone={signTone(funnel.sumNet)}
          hint={`по ${closed} завершённым позициям`}
        />
        <Stat
          title="Сумма за вычетом резерва"
          value={money(funnel.sumNetAfterReserve)}
          tone={signTone(funnel.sumNetAfterReserve)}
          hint="Чувствительность к резерву на издержки; не прогноз"
        />
      </div>
      {reasons.length > 0 && (
        <div className="flex flex-col gap-1">
          <h3 className="text-[11px] font-semibold text-muted uppercase">Главные причины</h3>
          <ul aria-label="Причины" className="flex flex-col gap-0.5">
            {reasons.map((one) => (
              <li key={one.code} className="flex gap-2">
                <span className="font-mono text-muted">{num(one.count)}</span>
                <span>{one.reason}</span>
              </li>
            ))}
          </ul>
        </div>
      )}
    </section>
  );
}

function FunnelTable({
  label,
  first,
  rows,
}: {
  readonly label: string;
  readonly first: string;
  readonly rows: readonly {
    key: string;
    name: React.ReactNode;
    funnel: CandidateFunnel;
  }[];
}) {
  return (
    <Table label={label}>
      <thead>
        <tr>
          {[
            first,
            'Идей',
            'Групп',
            'Допущено',
            'Исполнено',
            'Закрыто',
            'Недостаточно данных',
            'Средний итог',
            'Сумма',
          ].map((title, index) => (
            <Th key={title} className={index > 0 ? 'text-right' : ''}>
              {title}
            </Th>
          ))}
        </tr>
      </thead>
      <tbody>
        {rows.map(({ key, name, funnel }) => (
          <tr key={key} className="h-11 border-t border-line">
            <Td>{name}</Td>
            <Td className="text-right font-mono">{num(funnel.ideas)}</Td>
            <Td className="text-right font-mono">{num(funnel.groups)}</Td>
            <Td className="text-right font-mono">
              {num(funnel.admitted)} из {num(funnel.groups)}
            </Td>
            <Td className="text-right font-mono">
              {num(funnel.filled)} из {num(funnel.admitted)} ({percent(funnel.fillRate)})
            </Td>
            <Td className="text-right font-mono">
              {num(funnel.closed)} из {num(funnel.filled)}
            </Td>
            <Td className="text-right font-mono">{num(funnel.insufficient)}</Td>
            <Td className={`text-right font-mono ${signTone(funnel.meanNet)}`}>
              {money(funnel.meanNet)}
              <span className="block text-[11px] text-muted">
                {bps(funnel.meanNetBps)} · {rate(funnel.meanNetR)}
              </span>
            </Td>
            <Td className={`text-right font-mono ${signTone(funnel.sumNet)}`}>
              {money(funnel.sumNet)}
            </Td>
          </tr>
        ))}
      </tbody>
    </Table>
  );
}
