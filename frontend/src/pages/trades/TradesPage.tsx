import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useState } from 'react';

import { riskRefreshMs, riskStateKey } from '@/api/risk';
import {
  brokerLines,
  closeTrade,
  listTrades,
  notPlaced,
  resolveTrade,
  tokenRefusedTrade,
  type Trade,
  tradesKey,
} from '@/api/trades';
import { HaltBanner, RiskLink, RiskStrip } from '@/pages/risk/RiskStrip';
import { useRiskState } from '@/pages/risk/useRiskState';
import { localClock } from '@/shared/time';
import { Button, buttonLook } from '@/shared/ui/Button';
import { Dialog } from '@/shared/ui/Dialog';
import { Page, PageTitle } from '@/shared/ui/Page';
import { PagedTable } from '@/shared/ui/PagedTable';
import { Pager } from '@/shared/ui/Pager';
import { Tabs } from '@/shared/ui/Tabs';
import { useListSettings } from '@/shared/ui/useListSettings';
import { useNow } from '@/shared/ui/useNow';

import { AddToTrade } from './AddToTrade';
import { moneyWords, opensWords, signedIn } from './format';
import {
  amountText,
  closedTradeColumns,
  endless,
  isShare,
  openTradeColumns,
  tradeRowLabel,
} from './tradeColumns';
import { TradeWindow } from './TradeWindow';

export type TradesTab = 'open' | 'closed';

/**
 * «Сделки» (change take-idea-trades, spec idea-trades «Раздел „Сделки“», «Связь с биржей на экране», «Закрытие вручную»,
 * «Ошибку разбирает владелец»; spec trade-risk «Риск в „Сделках“»): the strip of the risk, the open and the closed trades
 * a page at a time. A row opens the window of its trade, named by the address (change add-trade-window, design.md,
 * decision 6); the name of the pair leads to its page. The open ones are read again every 5 s.
 */
export function TradesPage({
  tab,
  page,
  trade,
  onTrade,
  onPlace,
}: {
  readonly tab: TradesTab;
  readonly page: number;
  /** The trade whose window is open. */
  readonly trade: string | null;
  readonly onTrade: (id: string | null) => void;
  readonly onPlace: (tab: TradesTab, page: number) => void;
}) {
  const client = useQueryClient();
  const now = useNow(15_000);
  const risk = useRiskState('bybit');
  const shareRisk = useRiskState('tinvest');
  const openList = useListSettings('trades-open', { field: 'created', descending: true });
  const closedList = useListSettings('trades-closed', { field: 'exitTime', descending: true });
  const open = useQuery({
    queryKey: [...tradesKey, 'open', openList.sort, tab === 'open' ? page : 1, openList.pageSize],
    queryFn: () =>
      listTrades('open', {
        sort: openList.sort,
        page: tab === 'open' ? page : 1,
        pageSize: openList.pageSize,
      }),
    placeholderData: keepPreviousData,
    refetchInterval: riskRefreshMs,
  });
  const closed = useQuery({
    queryKey: [...tradesKey, 'closed', closedList.sort, page, closedList.pageSize],
    queryFn: () =>
      listTrades('closed', { sort: closedList.sort, page, pageSize: closedList.pageSize }),
    placeholderData: keepPreviousData,
    enabled: tab === 'closed',
  });
  const counts = (tab === 'open' ? open.data : closed.data) ?? open.data ?? closed.data;
  const none = counts !== undefined && Number(counts.open) === 0 && Number(counts.closed) === 0;

  const [asked, setAsked] = useState<Trade | null>(null);
  const [adding, setAdding] = useState<Trade | null>(null);
  const [refusal, setRefusal] = useState<string | null>(null);
  const refresh = async () => {
    await Promise.all([
      // The count of an add is not read again after the add: the field is emptied, and the next sum asks for its own.
      client.invalidateQueries({
        queryKey: tradesKey,
        predicate: (query) => query.queryKey[1] !== 'add',
      }),
      client.invalidateQueries({ queryKey: riskStateKey }),
    ]);
  };
  const [unchecked, setUnchecked] = useState<{ trade: Trade; reason: string } | null>(null);
  const resolve = useMutation({
    mutationFn: ({ trade, skipCheck }: { trade: Trade; skipCheck: boolean }) =>
      resolveTrade(trade.id, skipCheck),
    onSuccess: (result, { trade }) => {
      setUnchecked(null);
      if (result.ok) {
        setRefusal(null);
        void refresh();
      } else if (result.canSkipCheck) {
        // Bybit cannot be asked about the position: the owner is asked instead (review R1).
        setRefusal(null);
        setUnchecked({ trade, reason: result.reason });
      } else {
        setRefusal(`${trade.symbol}: ${result.reason}`);
      }
    },
    onError: (failure, { trade }) => setRefusal(`${trade.symbol}: ${failure.message}`),
  });
  const resolving = resolve.isPending ? resolve.variables.trade.id : null;

  const openWindow = (row: Trade) => onTrade(row.id);
  const rows = open.data?.items ?? [];
  const closedRows = closed.data?.items ?? [];
  const errored = rows.filter(
    (trade) => trade.state === 'error' && trade.reason && !tokenRefusedTrade(trade),
  );
  const tokens = rows.filter(tokenRefusedTrade);
  const unplaced = rows.flatMap(notPlaced);
  const loose = [...rows, ...closedRows].flatMap(brokerLines);
  const polled = [
    ...(risk.data?.polled ?? []).map((account) => ({ ...account, exchange: 'Bybit' })),
    ...(shareRisk.data?.polled ?? []).map((account) => ({ ...account, exchange: 'Т-Инвест' })),
  ];

  // A strip for each exchange whose set is given or that has trades or accounts (spec trade-risk «Полосы риска по биржам»).
  const shares = [...rows, ...closedRows].some(isShare);
  const shareStrip =
    shareRisk.data !== undefined &&
    (shareRisk.data.limitsSet ||
      Number(shareRisk.data.exchangeAccounts) > 0 ||
      Number(shareRisk.data.openTrades) > 0 ||
      shares ||
      Number(counts?.shareClosedResult ?? 0) !== 0 ||
      Number(counts?.shareClosedFees ?? 0) !== 0 ||
      Number(counts?.shareOpenUnrealised ?? 0) !== 0);
  const bothStrips =
    shareStrip && risk.data?.limitsSet === true && shareRisk.data?.limitsSet === true;
  const sessionOpen = open.data?.sessionOpen ?? shareRisk.data?.sessionOpen;
  const opens = open.data?.opens ?? shareRisk.data?.opens;

  return (
    <Page>
      <PageTitle
        title="Сделки"
        hint="Реальные сделки по идеям на Bybit и по акциям через Т-Инвест. Стоп и цель стоят у биржи или брокера, в срок сделку закрывает стенд."
      >
        <Link to="/risk" className={buttonLook('ghost')}>
          Риск →
        </Link>
      </PageTitle>
      {risk.data?.halt.haltedAt != null && (
        <HaltBanner halt={risk.data.halt} exchange="bybit" named={shareStrip}>
          <Link to="/risk" className={buttonLook('ghost')}>
            Открыть «Риск» →
          </Link>
        </HaltBanner>
      )}
      {shareRisk.data?.halt.haltedAt != null && (
        <HaltBanner halt={shareRisk.data.halt} exchange="tinvest">
          <RiskLink exchange="tinvest" className={buttonLook('ghost')}>
            Открыть «Риск» →
          </RiskLink>
        </HaltBanner>
      )}
      {risk.data &&
        (risk.data.limitsSet ? (
          <RiskStrip
            state={risk.data}
            named={bothStrips}
            closed={
              counts === undefined
                ? undefined
                : { result: counts.closedResult, fees: counts.closedFees }
            }
            unrealised={counts?.openUnrealised}
          />
        ) : (
          <p
            role="status"
            className="rounded-[10px] border border-line bg-panel px-6 py-5 text-warn"
          >
            Задайте пределы в разделе{' '}
            <Link to="/risk" className="underline">
              Риск
            </Link>
            , чтобы входить в идеи.
          </p>
        ))}
      {shareStrip &&
        shareRisk.data &&
        (shareRisk.data.limitsSet ? (
          <RiskStrip
            state={shareRisk.data}
            named={bothStrips}
            closed={
              counts === undefined
                ? undefined
                : { result: counts.shareClosedResult, fees: counts.shareClosedFees }
            }
            unrealised={counts?.shareOpenUnrealised}
          />
        ) : (
          <p
            role="status"
            className="rounded-[10px] border border-line bg-panel px-6 py-5 text-warn"
          >
            Задайте пределы Т-Инвест в разделе{' '}
            <RiskLink exchange="tinvest" className="underline">
              Риск
            </RiskLink>
            , чтобы входить в идеи акций.
          </p>
        ))}
      {polled.length > 0 && (
        <ul aria-label="Связь с биржей" className="flex flex-col gap-1 text-warn">
          {polled.map((account) => (
            <li key={account.id}>
              {account.name} ведётся опросом с {localClock(Number(account.since))}: поток{' '}
              {account.exchange} оборван
            </li>
          ))}
        </ul>
      )}
      {(loose.length > 0 || tokens.length > 0) && (
        <ul aria-label="Брокер" className="flex flex-col gap-1 text-warn">
          {loose.map((line) => (
            <li key={line}>{line}</li>
          ))}
          {tokens.map((trade) => (
            <li key={trade.id}>
              {trade.reason}{' '}
              <Link to="/accounts" className="underline">
                Аккаунты →
              </Link>
            </li>
          ))}
        </ul>
      )}
      {none ? (
        <section
          aria-label="Сделок нет"
          className="flex flex-col items-center gap-3 rounded-[10px] border border-dashed border-line bg-panel px-6 py-16"
        >
          <h2 className="text-base font-bold">Сделок пока нет</h2>
          <p className="text-muted">Сделка открывается кнопкой «Войти» у идеи.</p>
          <Link to="/ideas" className={buttonLook('ghost')}>
            Идеи
          </Link>
        </section>
      ) : (
        <section aria-label="Сделки" className="flex flex-col gap-5">
          <Tabs
            label="Сделки"
            value={tab}
            className="border-b border-line"
            tabs={[
              { value: 'open', label: 'Открытые', count: counts ? Number(counts.open) : undefined },
              {
                value: 'closed',
                label: 'Закрытые',
                count: counts ? Number(counts.closed) : undefined,
              },
            ]}
            onChange={(next) => onPlace(next, 1)}
          />
          {open.isError && tab === 'open' && (
            <p role="alert" className="text-err">
              {open.error.message}
            </p>
          )}
          {closed.isError && tab === 'closed' && (
            <p role="alert" className="text-err">
              {closed.error.message}
            </p>
          )}
          {tab === 'open' && open.data && (
            <>
              <PagedTable
                label="Открытые сделки"
                columns={openTradeColumns(
                  now,
                  setAsked,
                  (trade) => resolve.mutate({ trade, skipCheck: false }),
                  resolving,
                  sessionOpen,
                  setAdding,
                )}
                dense
                rows={open.data.items}
                sort={openList.sort}
                rowKey={(trade) => trade.id}
                rowLabel={tradeRowLabel}
                onSort={(sort) => {
                  openList.setSort(sort);
                  onPlace('open', 1);
                }}
                onOpen={openWindow}
              />
              {open.data.items.length === 0 && <p className="text-muted">Открытых сделок нет.</p>}
              <Pager
                total={Number(open.data.total)}
                page={page}
                pageSize={openList.pageSize}
                onPage={(next) => onPlace('open', next)}
                onPageSize={(size) => {
                  openList.setPageSize(size);
                  onPlace('open', 1);
                }}
              />
            </>
          )}
          {tab === 'closed' && closed.data && (
            <>
              <PagedTable
                label="Закрытые сделки"
                columns={closedTradeColumns}
                dense
                rows={closed.data.items}
                sort={closedList.sort}
                rowKey={(trade) => trade.id}
                rowLabel={tradeRowLabel}
                onSort={(sort) => {
                  closedList.setSort(sort);
                  onPlace('closed', 1);
                }}
                onOpen={openWindow}
              />
              {closed.data.items.length === 0 && <p className="text-muted">Закрытых сделок нет.</p>}
              <Pager
                total={Number(closed.data.total)}
                page={page}
                pageSize={closedList.pageSize}
                onPage={(next) => onPlace('closed', next)}
                onPageSize={(size) => {
                  closedList.setPageSize(size);
                  onPlace('closed', 1);
                }}
              />
            </>
          )}
          {tab === 'open' &&
            errored.map((trade) => (
              <p key={trade.id} role="alert" className="text-err">
                Ошибка · {trade.symbol}: {trade.reason}
              </p>
            ))}
          {tab === 'open' &&
            unplaced.map((line) => (
              <p key={line} role="alert" className="text-warn">
                {line}
              </p>
            ))}
          {refusal !== null && (
            <p role="alert" className="text-err">
              {refusal}
            </p>
          )}
        </section>
      )}
      {unchecked !== null && (
        <Dialog
          label="Позиция на Bybit закрыта?"
          title="Позиция на Bybit закрыта?"
          onClose={() => setUnchecked(null)}
        >
          <p className="text-muted">{unchecked.reason}</p>
          <p className="text-muted">
            Стенд не может спросить Bybit о позиции {unchecked.trade.symbol}. Если вы закрыли её на
            Bybit, сделка закроется «на бирже» без проверки, итог — по исполнениям, которые стенд
            нашёл.
          </p>
          <span className="flex justify-end gap-2">
            <Button onClick={() => setUnchecked(null)}>Не разбирать</Button>
            <Button
              variant="danger"
              className="border border-err"
              disabled={resolve.isPending}
              onClick={() => resolve.mutate({ trade: unchecked.trade, skipCheck: true })}
            >
              Позиция закрыта — разобрать
            </Button>
          </span>
        </Dialog>
      )}
      {/* One dialog at a time: the question «Позиция на Bybit закрыта?» goes first, and the window of the trade in the
          address comes back after it. */}
      {trade !== null && asked === null && unchecked === null && adding === null && (
        <TradeWindow
          key={trade}
          id={trade}
          initial={
            open.data?.items.find((row) => row.id === trade) ??
            closed.data?.items.find((row) => row.id === trade)
          }
          onClose={() => onTrade(null)}
          onCloseTrade={(row) => {
            // The question of the row takes the place of the window, which does not come back after it (design.md,
            // decision 9).
            onTrade(null);
            setAsked(row);
          }}
          onRefresh={refresh}
        />
      )}
      {adding !== null && (
        <AddDialog
          trade={adding}
          onClose={() => setAdding(null)}
          onAdded={async () => {
            setAdding(null);
            await refresh();
          }}
        />
      )}
      {asked !== null && (
        <CloseDialog
          trade={asked}
          sessionOpen={sessionOpen}
          opens={opens}
          onClose={() => setAsked(null)}
          onDone={(reason) => {
            setAsked(null);
            setRefusal(reason === null ? null : `${asked.symbol}: ${reason}`);
            void refresh();
          }}
        />
      )}
    </Page>
  );
}

/**
 * The window of an add from the row of «Сделки» (change add-to-trade, design.md, decision 11; spec idea-trades «Добавка из
 * строки „Сделок“»): the pair, the side, the amount of the trade and its result now over the same count and checks as the
 * block «Добавить» of the window of the trade. It closes once the add is written.
 */
function AddDialog({
  trade,
  onClose,
  onAdded,
}: {
  readonly trade: Trade;
  readonly onClose: () => void;
  readonly onAdded: () => Promise<void>;
}) {
  const side = trade.side === 'short' ? 'Шорт' : 'Лонг';
  const title = `Добавить к ${trade.symbol} по рынку`;
  return (
    <Dialog label={title} className="w-[560px]" onClose={onClose}>
      <header className="flex items-start justify-between gap-3">
        <h2 className="text-base font-bold">{title}</h2>
        <Button variant="plain" size="sm" aria-label="Закрыть окно" onClick={onClose}>
          ×
        </Button>
      </header>
      <p className="-mt-2 text-muted">
        {side} на {moneyWords(trade.totalAmount, trade.currency)} · {String(trade.leverage)}×
        {trade.manual ? ', вручную · без идеи' : ''}
        {trade.manual && endless(trade)
          ? ', без срока.'
          : `, сейчас ${signedIn(trade.unrealised, trade.currency)}. Срок, цель и плечо прежние.`}
      </p>
      <AddToTrade
        trade={trade}
        note="Сервер повторит проверки при добавке и перед отправкой. После добавки окно закроется, строка покажет сумму с добавками."
        onCancel={onClose}
        onAdded={onAdded}
      />
    </Dialog>
  );
}

/** The question before «Закрыть по рынку» (spec idea-trades «Закрытие вручную»): it names the pair, side, amount, result. */
function CloseDialog({
  trade,
  sessionOpen,
  opens,
  onClose,
  onDone,
}: {
  readonly trade: Trade;
  readonly sessionOpen: boolean | null | undefined;
  readonly opens: number | string | null | undefined;
  readonly onClose: () => void;
  readonly onDone: (refusal: string | null) => void;
}) {
  const close = useMutation({
    mutationFn: () => closeTrade(trade.id),
    onSuccess: (result) => onDone(result.ok ? null : result.reason),
    onError: (failure) => onDone(failure.message),
  });
  const side = trade.side === 'short' ? 'Шорт' : 'Лонг';
  return (
    <Dialog
      label={`Закрыть ${trade.symbol} по рынку?`}
      title={`Закрыть ${trade.symbol} по рынку?`}
      onClose={onClose}
    >
      <p className="text-muted">
        {side} на{' '}
        {isShare(trade) ? amountText(trade) : `${moneyWords(trade.totalAmount, trade.currency)}`},
        сейчас {signedIn(trade.unrealised, trade.currency)}. Стенд{' '}
        {trade.side === 'short' ? 'купит' : 'продаст'} всю позицию по рынку; стоп и цель{' '}
        {isShare(trade) ? 'снимет стенд' : 'снимет биржа'}.
      </p>
      {isShare(trade) && sessionOpen === false && (
        <p className="text-warn">
          Основная сессия закрыта: заявка уйдёт после открытия
          {opens === null || opens === undefined ? '' : `, ${opensWords(opens, Date.now())}`}; стоп
          и цель у брокера стоят до этого.
        </p>
      )}
      <span className="flex justify-end gap-2">
        <Button onClick={onClose}>Не закрывать</Button>
        <Button
          variant="danger"
          className="border border-err"
          disabled={close.isPending}
          onClick={() => close.mutate()}
        >
          Закрыть по рынку
        </Button>
      </span>
    </Dialog>
  );
}
