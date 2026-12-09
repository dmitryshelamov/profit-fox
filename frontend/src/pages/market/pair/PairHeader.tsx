import { Link } from '@tanstack/react-router';
import { useId } from 'react';

import type { MarketPair, PairLiquidations, PairLongShort } from '@/api/market';
import { isInstrumentKind, kindWords } from '@/modules/instrument-kind/useInstrumentKind';
import { PairTradeMark } from '@/pages/trades/ManualEntry';
import { Badge } from '@/shared/ui/Badge';
import { useNow } from '@/shared/ui/useNow';

import {
  amountIn,
  amountText,
  changeText,
  changeTone,
  liquidationLongsText,
  liquidationText,
  priceIn,
  rateText,
  tradingText,
} from '../format';

/** The time to the next payment as «01:27:55»; a dash when it is not known. */
export function untilPayment(next: number | null | undefined, now: number): string {
  if (next === null || next === undefined) {
    return '—';
  }

  const left = Math.max(0, Math.floor((next - now) / 1000));
  const parts = [Math.floor(left / 3600), Math.floor((left % 3600) / 60), left % 60];
  return parts.map((part) => String(part).padStart(2, '0')).join(':');
}

/** A tile of the header (mockup 34): its caption over its value, and a quiet line under the value when given. */
function Tile({
  title,
  value,
  tone = 'text-text',
  extra,
  extraTone = '',
  under,
}: {
  readonly title: string;
  readonly value: string;
  readonly tone?: string;
  readonly extra?: string;
  readonly extraTone?: string;
  /** A quiet line under the value, with its own name. */
  readonly under?: { readonly label: string; readonly text: string };
}) {
  return (
    <div role="group" className="flex flex-col gap-1">
      <span className="text-[11px] font-semibold whitespace-nowrap text-muted uppercase">
        {title}
      </span>
      <span className={`font-mono text-[16px] whitespace-nowrap ${tone}`} aria-label={title}>
        {value}
        {extra !== undefined && <span className={`ml-2 text-[12px] ${extraTone}`}>{extra}</span>}
      </span>
      {under && (
        <span aria-label={under.label} className="text-[11px] whitespace-nowrap text-faint">
          {under.text}
        </span>
      )}
    </div>
  );
}

/** How old the last point of the long/short ratio may be for its tile (spec pair-long-short «Точка устарела»). */
const longShortFresh = 15 * 60_000;

/** What the tile of the ratio counts: the accounts, not the size of their positions (spec «Подсказка»). */
const longShortTip = 'Доля аккаунтов Bybit с позицией в лонге и в шорте, без учёта размера позиций';

/**
 * The tile «Лонги / шорты» (change redesign-pair-page, spec pair-long-short «Плитка «Лонги / шорты»»): the shares of the
 * accounts in a long and in a short of the last point in whole percent, and a bar split in that proportion, green for the
 * longs; a dash without a point or with one older than 15 minutes. Its tip says that it counts accounts.
 */
function LongShortTile({
  ratio,
  now,
}: {
  readonly ratio: PairLongShort | undefined;
  readonly now: number;
}) {
  const tip = useId();
  const last = ratio?.last ?? null;
  const fresh = last !== null && now - Number(last.time) <= longShortFresh;
  const longs = fresh ? Math.round(Number(last.long) * 10_000) / 100 : null;
  return (
    <div role="group" className="flex flex-col gap-1" title={longShortTip} aria-describedby={tip}>
      <span className="text-[11px] font-semibold whitespace-nowrap text-muted uppercase">
        Лонги / шорты
      </span>
      <span
        className="font-mono text-[16px] whitespace-nowrap text-text"
        aria-label="Лонги / шорты"
      >
        {fresh
          ? `${Math.round(Number(last.long) * 100)} / ${Math.round(Number(last.short) * 100)} %`
          : '—'}
      </span>
      {longs !== null && (
        <span className="flex h-1 w-24 overflow-hidden rounded-full bg-err/70" aria-hidden="true">
          <span data-testid="long-bar" className="h-full bg-ok" style={{ width: `${longs}%` }} />
        </span>
      )}
      <span id={tip} hidden>
        {longShortTip}
      </span>
    </div>
  );
}

/** The window of 24 hours of the liquidations of a pair; undefined until they answer, while they load and after a failure. */
export function liquidationDayOf(liquidations: PairLiquidations | undefined) {
  return liquidations === undefined || liquidations.loading
    ? undefined
    : liquidations.windows.find((window) => Number(window.minutes) === 1440);
}

/** The words under a sum of liquidations: the share of longs and «неполные» for minutes heard not wholly; null for none. */
export function liquidationNote(window: {
  readonly longs: number | string;
  readonly shorts: number | string;
  readonly incomplete: boolean;
}): string | null {
  const words = [
    liquidationLongsText(window.longs, window.shorts),
    window.incomplete ? 'неполные' : null,
  ].filter((word) => word !== null);
  return words.length === 0 ? null : words.join(' · ');
}

/**
 * The tile «Ликвидации 24 ч» (change redesign-pair-page, spec pair-liquidations «Плитка «Ликвидации 24 ч»»): the sum of the
 * liquidations of longs and shorts of the day and under it the share of longs, `0` without the share for a day without
 * liquidations, «неполные» for a day with minutes heard not wholly; a dash until they answer and after a failure.
 */
function LiquidationsTile({
  liquidations,
}: {
  readonly liquidations: PairLiquidations | undefined;
}) {
  const day = liquidationDayOf(liquidations);
  const sum = day === undefined ? null : Number(day.longs) + Number(day.shorts);
  const note = day === undefined ? null : liquidationNote(day);
  return (
    <Tile
      title="Ликвидации 24 ч"
      value={sum === null ? '—' : sum === 0 ? '0' : `${liquidationText(sum)} $`}
      {...(note === null ? {} : { under: { label: 'Доля лонгов в ликвидациях', text: note } })}
    />
  );
}

/**
 * The header of the page of a pair (spec market-overview «Страница пары», mockup 34): the symbol, its kind and its
 * market, and the tiles of the pair — the price with its change, the turnover, the open interest, funding and the time to
 * the payment; a share of MOEX has its lot, its short and its trading instead. A value not counted yet is a dash in its
 * tile, and the other tiles stay.
 */
export function PairHeader({
  symbol,
  pair,
  problem,
  longShort,
  liquidations,
  interestPlace,
}: {
  readonly symbol: string;
  readonly pair: MarketPair | undefined;
  readonly problem: string | null;
  /** The long/short ratio of the pair (change redesign-pair-page); undefined until it answers or for a share. */
  readonly longShort?: PairLongShort;
  /** The liquidations of the pair (change redesign-pair-page); undefined until they answer, after a failure or for a share. */
  readonly liquidations?: PairLiquidations;
  /**
   * The share of the daily values of the open interest of the year the current one is over (spec pair-summary «Место OI за
   * год»); none for a pair with fewer than 30 of them.
   */
  readonly interestPlace?: number | string | null;
}) {
  const now = useNow();

  return (
    <header
      aria-label="Шапка пары"
      // From 1280 pixels the symbol stands left and the tiles right of it in one row, as the mockup 34 lays them out —
      // the longest symbol, 1000000BABYDOGEUSDT, with its marks under it; narrower the tiles stand under it in a grid
      // (defect 8 of the stand and its review).
      className="flex flex-col gap-4 min-[1280px]:flex-row min-[1280px]:items-end min-[1280px]:justify-between min-[1280px]:gap-x-8"
    >
      <div className="flex min-w-0 flex-col gap-1">
        <Link to="/market" className="text-[12px] text-muted hover:text-text">
          ← Рынок
        </Link>
        <span className="flex flex-wrap items-center gap-x-3 gap-y-1">
          <h1 className="font-mono text-[22px] font-bold">{symbol}</h1>
          {pair && isInstrumentKind(pair.kind) && (
            // The kind of the pair, a quiet word as the captions of the figures (change add-instrument-kind-filter).
            <span aria-label="Вид пары" className="text-[12px] text-muted">
              {kindWords[pair.kind].one}
            </span>
          )}
          <Badge tone="muted">{pair?.share ? 'акция · MOEX' : 'бессрочный · Bybit'}</Badge>
          {pair && !pair.share && <PairTradeMark symbol={symbol} />}
        </span>
        {pair?.share?.name && (
          <span aria-label="Название" className="text-[13px] text-muted">
            {pair.share.name}
          </span>
        )}
      </div>
      {problem !== null && (
        <p role="alert" className="text-err">
          {problem}
        </p>
      )}
      {pair && (
        <div
          className={`grid ${pair.share ? 'grid-cols-3' : 'grid-cols-4'} items-start gap-x-6 gap-y-3 min-[1280px]:flex min-[1280px]:shrink-0 min-[1280px]:flex-nowrap min-[1280px]:gap-x-6`}
        >
          <Tile
            title="Цена"
            value={priceIn(pair.price, pair.currency)}
            extra={`${changeText(pair.change24h)} за 24 ч`}
            extraTone={changeTone(pair.change24h)}
          />
          <Tile title="Оборот 24 ч" value={amountIn(pair.turnover24h, pair.currency)} />
          {pair.share ? (
            // A share has no open interest and no funding (change add-moex-shares): its lot, its short and its trading.
            <>
              <Tile title="Лот" value={`${Number(pair.share.lot)} шт`} />
              <Tile
                title="Шорт"
                value={pair.share.shortEnabled ? 'шорт разрешён' : 'шорт запрещён'}
              />
              <Tile
                title="Торги"
                value={tradingText(pair.trading)}
                tone={pair.trading?.open ? 'text-ok' : 'text-muted'}
              />
            </>
          ) : (
            <>
              <Tile
                title="OI"
                value={amountText(pair.openInterestUsdt)}
                {...(interestPlace == null
                  ? {}
                  : {
                      under: {
                        label: 'Место OI за год',
                        text: `выше ${Math.round(Number(interestPlace) * 100)} % за год`,
                      },
                    })}
              />
              <Tile title="Фандинг" value={rateText(pair.fundingRate)} tone="text-warn" />
              <Tile
                title="До выплаты"
                value={untilPayment(
                  pair.nextFunding == null ? null : Number(pair.nextFunding),
                  now,
                )}
              />
              <LiquidationsTile liquidations={liquidations} />
              <LongShortTile ratio={longShort} now={now} />
            </>
          )}
        </div>
      )}
    </header>
  );
}
