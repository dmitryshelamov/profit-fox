import { Link } from '@tanstack/react-router';
import type { ReactNode } from 'react';

import { exchangeNames, type Halt, type RiskExchange, type RiskState } from '@/api/risk';
import { momentText, signTone } from '@/pages/market/format';
import { amountWords, currencyWord, lossIn, plural, signedIn } from '@/pages/trades/format';
import { buttonLook } from '@/shared/ui/Button';

function Cell({
  title,
  ratio,
  tone,
  children,
}: {
  readonly title: string;
  readonly ratio?: number;
  readonly tone?: string;
  readonly children: ReactNode;
}) {
  return (
    <div className="flex min-w-0 flex-1 flex-col gap-1.5 px-5">
      <span className="text-[11px] font-semibold text-muted uppercase">{title}</span>
      <span className="font-mono text-base font-semibold">{children}</span>
      {ratio !== undefined && (
        <span aria-hidden="true" className="h-1 rounded-full bg-chip">
          <span
            className={`block h-full rounded-full ${tone ?? 'bg-run'}`}
            style={{ width: `${Math.min(100, Math.max(0, ratio * 100))}%` }}
          />
        </span>
      )}
    </div>
  );
}

const share = (value: number, limit: number | string | null | undefined) =>
  limit === null || limit === undefined || Number(limit) <= 0 ? 0 : value / Number(limit);

/** The exchange of a state of the risk module: Bybit for the states that do not name one. */
const exchangeOf = (state: Pick<RiskState, 'exchange'>): RiskExchange =>
  state.exchange === 'tinvest' ? 'tinvest' : 'bybit';

/** The link to the section «Риск» on the tab of an exchange. */
export function RiskLink({
  exchange = 'bybit',
  className,
  children,
}: {
  readonly exchange?: RiskExchange;
  readonly className: string;
  readonly children: ReactNode;
}) {
  return exchange === 'tinvest' ? (
    <Link to="/risk" search={{ exchange: 'tinvest' }} className={className}>
      {children}
    </Link>
  ) : (
    <Link to="/risk" className={className}>
      {children}
    </Link>
  );
}

/**
 * The state of the risk module of one exchange (spec trade-risk «Состояние риска», «Полоса риска», «Полосы риска по биржам»):
 * the loss of the day, the open trades and the sum in trades, each beside its limit, and the trading Worker with the
 * streams of the exchange, in the currency of the exchange. «Сделки» gives `closed`: the net outcome of all the closed
 * trades — fees taken off, funding in — with the fees in brackets, beside the loss; and `unrealised`: the sum of the
 * results now of the open trades, as the column «Сейчас» shows them. With `named` the strip says its exchange and links to
 * its tab of «Риск»: «Сделки» names them when there are two.
 */
export function RiskStrip({
  state,
  closed,
  unrealised,
  named = false,
}: {
  readonly state: RiskState;
  readonly closed?: { readonly result: number | string; readonly fees: number | string };
  readonly unrealised?: number | string;
  readonly named?: boolean;
}) {
  const exchange = exchangeOf(state);
  const name = exchangeNames[exchange];
  const currency = state.currency;
  const word = currencyWord(currency);
  const dayLoss = Number(state.dayLoss);
  const streamed = Number(state.streamed);
  return (
    <section
      aria-label={exchange === 'bybit' ? 'Состояние риска' : `Состояние риска ${name}`}
      className="flex flex-col gap-3 rounded-[10px] border border-line bg-panel py-4"
    >
      {named && (
        <div className="flex items-center justify-between px-5">
          <h2 className="text-sm font-bold">{name}</h2>
          <RiskLink exchange={exchange} className={buttonLook('ghost')}>
            Риск {name} →
          </RiskLink>
        </div>
      )}
      <div className="flex divide-x divide-line">
        <Cell
          title={`Убыток за день · сутки ${exchange === 'tinvest' ? 'МСК' : 'UTC'}`}
          ratio={share(dayLoss, state.dayLimit)}
          tone="bg-err"
        >
          <span data-testid="day-loss">
            {lossIn(dayLoss, currency)} из {lossIn(state.dayLimit, currency)} {word}
          </span>
        </Cell>
        {closed !== undefined && (
          <Cell title="Итог закрытых · чистыми">
            <span data-testid="closed-result">
              <span className={signTone(closed.result)}>{signedIn(closed.result, currency)}</span>{' '}
              <span className="text-sm font-normal text-muted">
                (комиссия {Number(closed.fees).toFixed(2)})
              </span>
            </span>
          </Cell>
        )}
        {unrealised !== undefined && (
          <Cell title="Нереализованный PnL · открытые">
            <span data-testid="open-unrealised" className={signTone(unrealised)}>
              {signedIn(unrealised, currency)}
            </span>
          </Cell>
        )}
        <Cell title="Открытые сделки" ratio={share(Number(state.openTrades), state.maxOpenTrades)}>
          {String(state.openTrades)} из {String(state.maxOpenTrades ?? '—')}
        </Cell>
        <Cell title="В сделках" ratio={share(Number(state.openAmount), state.maxTotalAmount)}>
          {amountWords(state.openAmount)} из {amountWords(state.maxTotalAmount)} {word}
        </Cell>
        <Cell title="Торговый Worker">
          <span className="flex items-center gap-2 font-sans">
            <span
              aria-hidden="true"
              className={`size-2 rounded-full ${state.traderAlive ? 'bg-ok' : 'bg-err'}`}
            />
            {state.traderAlive ? 'работает' : 'не работает'}
          </span>
          <span className="font-sans text-xs font-normal text-muted">
            {name}: поток · {streamed} {plural(streamed, ['аккаунт', 'аккаунта', 'аккаунтов'])}
          </span>
        </Cell>
      </div>
    </section>
  );
}

/**
 * The emergency stop on the screen (spec trade-risk «Стоп-кран на экране», «Баннер называет биржу»): the moment, the loss
 * and the limit in the currency of its exchange, the pairs it did not close. The banner of T-Invest, and of Bybit when
 * `named`, says its exchange. «Риск» puts its button in `children`; «Сделки» a link to «Риск».
 */
export function HaltBanner({
  halt,
  exchange = 'bybit',
  named = exchange === 'tinvest',
  children,
}: {
  readonly halt: Halt;
  readonly exchange?: RiskExchange;
  readonly named?: boolean;
  readonly children?: ReactNode;
}) {
  const notClosed = halt.notClosed;
  const word = currencyWord(exchange === 'tinvest' ? 'RUB' : 'USDT');
  return (
    <section
      aria-label="Баннер стоп-крана"
      className="flex items-center justify-between gap-6 rounded-[10px] border border-err bg-err-bg px-6 py-5"
    >
      <div className="flex flex-col gap-1.5">
        <h2 className="text-base font-bold text-err">
          Стоп-кран{named ? ` ${exchangeNames[exchange]}` : ''} · {momentText(halt.haltedAt)}
        </h2>
        <p>
          Убыток за день {Number(halt.loss).toFixed(2)} {word} при пределе{' '}
          {Number(halt.limit).toFixed(2)}.{' '}
          {exchange === 'tinvest'
            ? 'Все сделки по акциям закрываются по рынку, вход по акциям запрещён.'
            : 'Все сделки закрыты по рынку, вход в идеи запрещён.'}
        </p>
        <p className="text-xs text-muted">
          {notClosed.length > 0 && (
            <>
              Не закрыты: <span className="font-mono">{notClosed.join(', ')}</span> в состоянии
              «Ошибка».{' '}
            </>
          )}
          После снятия запрета убыток дня считается заново.
        </p>
      </div>
      {children}
    </section>
  );
}
