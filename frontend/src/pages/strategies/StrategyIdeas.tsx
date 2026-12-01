import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';

import { api, type RequestError, unwrap } from '@/api/client';
import { getScannerState, setStrategyIdeas } from '@/api/ideas';
import type { StrategyListItem } from '@/api/strategies';
import { incompleteWarmup, warmupText } from '@/pages/ideas/sharesWarmup';
import { timeframes } from '@/preview/preview';
import { Badge } from '@/shared/ui/Badge';
import { Button } from '@/shared/ui/Button';
import { Dialog } from '@/shared/ui/Dialog';
import { Switch } from '@/shared/ui/Switch';
import { VersionBadge } from '@/shared/ui/VersionBadge';

/**
 * The ideas of a strategy in its row (spec strategy-ideas «Идеи в списке стратегий»): a strategy for a bot gives none;
 * a category of ideas has the switch and the badges of its timeframes, or «выключена». The badges open the window of the
 * switch and the five timeframes; turning on without a timeframe opens it too.
 */
export function StrategyIdeasCell({ strategy }: { readonly strategy: StrategyListItem }) {
  const [open, setOpen] = useState(false);
  const queries = useQueryClient();
  const enabled = strategy.ideas?.enabled === true;
  const chosen = strategy.ideas?.timeframes ?? [];
  // The timeframes of the shares of MOEX beside them, apart (change add-moex-ideas, spec «Идеи по акциям в списке»).
  const shareChosen = strategy.shareIdeas?.enabled === true ? strategy.shareIdeas.timeframes : [];
  // A refusal of the switch of the row opens the window with its reason (task 18.28, spec «Отказ в окне»).
  const [refused, setRefused] = useState<readonly RequestError[]>([]);

  if (strategy.kind === 'bot') {
    return <span className="text-xs text-faint">не даёт идей</span>;
  }

  const toggle = async (on: boolean) => {
    if (on && chosen.length === 0) {
      setOpen(true);
      return;
    }

    // A failure (the network, a 5xx) is shown in the window like a refusal, and the switch shows what the server keeps
    // (task 21.4, as task 20.3 did for the window).
    try {
      const result = await setStrategyIdeas(strategy.name, on, chosen);
      if (!result.ok) {
        setRefused(result.errors);
        setOpen(true);
      }
    } catch (error) {
      setRefused([{ code: 'RequestFailed', reason: failureOf(error) }]);
      setOpen(true);
    } finally {
      await queries.invalidateQueries({ queryKey: ['strategies'] });
    }
  };

  return (
    <span className="flex items-center gap-2">
      <Switch
        label={`Идеи ${strategy.name}`}
        checked={enabled}
        onChange={(on) => void toggle(on)}
      />
      <button
        type="button"
        aria-label={`Таймфреймы идей ${strategy.name}`}
        className="flex cursor-pointer items-center gap-1.5"
        onClick={() => setOpen(true)}
      >
        {enabled || shareChosen.length > 0 ? (
          <>
            {enabled &&
              chosen.map((timeframe) => (
                <Badge key={timeframe} mono>
                  {timeframe}
                </Badge>
              ))}
            {shareChosen.map((timeframe) => (
              <Badge key={`moex-${timeframe}`} mono>
                MOEX {timeframe}
              </Badge>
            ))}
          </>
        ) : (
          <span className="text-xs text-muted hover:text-text">выключена</span>
        )}
      </button>
      {open && (
        <IdeasWindow
          strategy={strategy}
          refused={refused}
          onClose={() => {
            setOpen(false);
            setRefused([]);
          }}
        />
      )}
    </span>
  );
}

type Exchange = 'bybit' | 'tinvest';

/** A share has no candle of 1d (change add-moex-ideas, spec «Дневной таймфрейм»). */
const offeredOn = (exchange: Exchange) =>
  exchange === 'tinvest' ? timeframes.filter((timeframe) => timeframe !== '1d') : timeframes;

/**
 * The inclusion of a strategy on one exchange in the window: each change is sent at once, one after the other in the
 * order made; a refusal is kept with its reasons and takes the change back to what the server keeps.
 */
function useIdeasBlock(
  strategy: StrategyListItem,
  exchange: Exchange,
  refused: readonly RequestError[],
) {
  const queries = useQueryClient();
  const initial = exchange === 'tinvest' ? strategy.shareIdeas : strategy.ideas;
  const [enabled, setEnabled] = useState(initial?.enabled === true);
  const [chosen, setChosen] = useState<readonly string[]>(initial?.timeframes ?? []);
  const [errors, setErrors] = useState<readonly RequestError[]>(refused);
  // What the server keeps, as it last answered: a refused change goes back to it (task 18.28), not to the set the window
  // showed before the change, which an earlier change still going may not leave on the server (task 19.13).
  const kept = useRef({
    enabled: initial?.enabled === true,
    timeframes: initial?.timeframes ?? [],
  });
  // The changes go one after the other, in the order they were made; once none is left to go, the window shows what the
  // server keeps.
  const queue = useRef<Promise<void>>(Promise.resolve());
  const waiting = useRef(0);

  const send = (on: boolean, next: readonly string[]) => {
    const ordered = offeredOn(exchange).filter((timeframe) => next.includes(timeframe));
    setChosen(ordered);
    waiting.current += 1;
    // A step that fails (the network, a 5xx) is shown and taken back like a refusal, and the queue goes on: the step
    // catches its own failure, so the next change is still sent and the count of the changes going still falls (task
    // 20.3).
    queue.current = queue.current.then(async () => {
      let failed = false;
      try {
        const result = await setStrategyIdeas(
          strategy.name,
          on,
          ordered,
          exchange === 'tinvest' ? 'tinvest' : undefined,
        );
        if (result.ok) {
          kept.current = { enabled: result.value.enabled, timeframes: result.value.timeframes };
          setErrors([]);
        } else {
          failed = true;
          setErrors(result.errors);
        }
      } catch (error) {
        failed = true;
        setErrors([{ code: 'RequestFailed', reason: failureOf(error) }]);
      } finally {
        waiting.current -= 1;
      }

      if (waiting.current === 0 || failed) {
        setChosen(kept.current.timeframes);
        setEnabled(kept.current.enabled);
      }

      await queries.invalidateQueries({ queryKey: ['strategies'] });
    });
    return queue.current;
  };

  return { enabled, chosen, errors, send };
}

type Block = ReturnType<typeof useIdeasBlock>;

/** The switch of a block with the label the tests and the readers of the screen know it by. */
function BlockSwitch({ block, label }: { readonly block: Block; readonly label: string }) {
  return (
    <Switch
      label={label}
      checked={block.enabled}
      onChange={(on) => void block.send(on, block.chosen)}
    />
  );
}

/** The timeframes of a block, a button each, and the reasons of the last refusal under them. */
function BlockBody({
  block,
  exchange,
  label,
}: {
  readonly block: Block;
  readonly exchange: Exchange;
  readonly label: string;
}) {
  return (
    <>
      <span className="text-[11px] font-semibold text-muted uppercase">Таймфреймы</span>
      <span role="group" aria-label={label} className="grid grid-cols-5 gap-2">
        {offeredOn(exchange).map((timeframe) => {
          const on = block.chosen.includes(timeframe);
          return (
            <button
              key={timeframe}
              type="button"
              aria-pressed={on}
              className={`h-8 cursor-pointer rounded-md border font-mono text-[12px] ${on ? 'border-accent bg-accent/15 text-text' : 'border-line text-muted hover:text-text'}`}
              onClick={() =>
                void block.send(
                  block.enabled,
                  on
                    ? block.chosen.filter((item) => item !== timeframe)
                    : [...block.chosen, timeframe],
                )
              }
            >
              {timeframe}
            </button>
          );
        })}
      </span>
      {block.errors.length > 0 && (
        <ul role="alert" aria-label="Отказ" className="flex flex-col gap-1 text-err">
          {block.errors.map((error) => (
            <li key={`${error.code}:${error.node ?? ''}:${error.field ?? ''}`}>{error.reason}</li>
          ))}
        </ul>
      )}
    </>
  );
}

/**
 * The warning of an incomplete warm-up of shares on a timeframe the block has on (change add-moex-ideas, spec «Включение
 * не отклонено»): the inclusion is kept; the nodes with a deeper window stay silent for now.
 */
function WarmupWarning({ block }: { readonly block: Block }) {
  const state = useQuery({ queryKey: ['scanner-state'], queryFn: getScannerState });
  const short = incompleteWarmup(state.data?.shares).filter((item) =>
    block.chosen.includes(item.timeframe),
  );
  if (!block.enabled || short.length === 0) {
    return null;
  }

  return (
    <p
      role="status"
      aria-label="Прогрев акций"
      className="rounded-md border border-warn/40 bg-warn-bg px-3 py-2 text-xs text-warn"
    >
      прогрев акций неполный: {short.map(warmupText).join('; ')}
    </p>
  );
}

/**
 * The window of the ideas of a strategy: each change is sent at once; a refusal stays in the window with its reason.
 * While the shares are on it has two blocks, «Bybit» and «Акции MOEX», each with its switch and timeframes (change
 * add-moex-ideas); with the shares off it is the one block of before.
 */
function IdeasWindow({
  strategy,
  refused,
  onClose,
}: {
  readonly strategy: StrategyListItem;
  /** The refusal of the switch of the row that opened the window. */
  readonly refused: readonly RequestError[];
  readonly onClose: () => void;
}) {
  const bybit = useIdeasBlock(strategy, 'bybit', refused);
  const moex = useIdeasBlock(strategy, 'tinvest', []);
  const shares = useQuery({
    queryKey: ['instruments', 'shares'],
    queryFn: async () => unwrap(await api.GET('/api/instruments/shares')),
    staleTime: 60_000,
  });
  const withShares = shares.data?.enabled === true;

  return (
    <Dialog label={`Идеи ${strategy.name}`} className="w-[420px]" onClose={onClose}>
      <span className="flex items-center gap-3">
        <h2 className="text-[15px] font-bold">Идеи · {strategy.name}</h2>
        <VersionBadge version={strategy.version} />
        {!withShares && (
          <span className="ml-auto">
            <BlockSwitch block={bybit} label="Идеи включены" />
          </span>
        )}
      </span>
      {withShares ? (
        <>
          <div role="group" aria-label="Bybit" className="flex flex-col gap-2">
            <span className="flex items-center gap-3">
              <h3 className="text-[13px] font-bold">Bybit</h3>
              <span className="ml-auto">
                <BlockSwitch block={bybit} label="Идеи Bybit включены" />
              </span>
            </span>
            <BlockBody block={bybit} exchange="bybit" label="Таймфреймы Bybit" />
          </div>
          <div role="group" aria-label="Акции MOEX" className="flex flex-col gap-2">
            <span className="flex items-center gap-3">
              <h3 className="text-[13px] font-bold">Акции MOEX</h3>
              <span className="ml-auto">
                <BlockSwitch block={moex} label="Идеи по акциям включены" />
              </span>
            </span>
            <BlockBody block={moex} exchange="tinvest" label="Таймфреймы акций" />
            <WarmupWarning block={moex} />
          </div>
        </>
      ) : (
        <BlockBody block={bybit} exchange="bybit" label="Таймфреймы" />
      )}
      <p className="text-xs text-muted">
        Идеи считаются по последней сохранённой версии и её параметрам.
      </p>
      <span className="flex justify-end">
        <Button onClick={onClose}>Закрыть</Button>
      </span>
    </Dialog>
  );
}

/** The words of a change that failed: the message of the answer, or of the network. */
function failureOf(error: unknown): string {
  return error instanceof Error && error.message !== ''
    ? `Не сохранено: ${error.message}`
    : 'Не сохранено: сервис не ответил';
}
