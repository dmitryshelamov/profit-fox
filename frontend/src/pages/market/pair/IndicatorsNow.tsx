import type { ReactNode } from 'react';

import type { PairIndicators } from '@/api/market';

import { changeText, pointsText, priceWords, signTone } from '../format';

/** The captions of RSI by its timeframe (spec pair-summary «RSI и средние в «Индикаторах сейчас»»). */
const rsiCaptions: Readonly<Record<string, string>> = {
  '1h': 'RSI 1h',
  '4h': 'RSI 4h',
  '1d': 'RSI 1D',
  '1w': 'RSI 1W',
};

/** The words of the order of the price and the daily averages, and what each means. */
const orders: Readonly<Record<string, readonly [string, string, string]>> = {
  rising: ['восходящий', 'цена > SMA 50 > SMA 200', 'text-ok'],
  falling: ['нисходящий', 'цена < SMA 50 < SMA 200', 'text-err'],
  mixed: ['смешанный', 'нет порядка', 'text-text'],
};

type Value = number | string | null | undefined;

const none = (value: Value): value is null | undefined => value === null || value === undefined;

/** The mark of RSI: «перекуплен» from 70, «перепродан» to 30, «нейтрально» between; with its tone. */
function rsiMark(value: Value): readonly [string, string] {
  if (none(value)) {
    return ['', 'text-text'];
  }

  const rsi = Number(value);
  return rsi >= 70
    ? ['перекуплен', 'text-err']
    : rsi <= 30
      ? ['перепродан', 'text-ok']
      : ['нейтрально', 'text-text'];
}

/** A row of the block: its caption, its value in its tone, and a quiet line under them. */
function Row({
  caption,
  value,
  tone = 'text-text',
  note,
}: {
  readonly caption: string;
  readonly value: string;
  readonly tone?: string;
  readonly note?: string;
}) {
  return (
    <div className="grid grid-cols-[1fr_auto] gap-x-3 py-1.5 text-[12px]">
      <dt className="text-text">{caption}</dt>
      <dd className={`text-right font-mono ${tone}`}>{value}</dd>
      <dd className="col-span-2 text-[11px] text-faint">{note}</dd>
    </div>
  );
}

/** A part of the block under its heading, a line above every part but the first. */
function Part({ title, children }: { readonly title: string; readonly children: ReactNode }) {
  return (
    <div className="flex flex-col border-t border-line/60 pt-2 first:border-t-0 first:pt-0">
      <h3 className="text-[11px] font-semibold text-muted">{title}</h3>
      <dl className="flex flex-col">{children}</dl>
    </div>
  );
}

/**
 * The block «Индикаторы сейчас» of the column of a pair (change redesign-pair-page, spec pair-summary, mockup 41): RSI 14
 * of `1h`, `4h`, `1D` and `1W` with its mark, the distance of the price from the daily SMA 50 and SMA 200 and their
 * order, the pair against BTC over 7 and 30 days in points with its correlation and beta — none on the page of `BTCUSDT`
 * and of a share —, and the volatility: the deviation of the daily changes of 30 days. An empty value is a dash.
 */
export function IndicatorsNow({ indicators }: { readonly indicators: PairIndicators }) {
  const order = none(indicators.order) ? undefined : orders[indicators.order];
  const btc = indicators.againstBtc ?? null;
  const against = (value: Value) =>
    none(value) ? undefined : Number(value) >= 0 ? 'сильнее BTC' : 'слабее BTC';

  return (
    <div className="flex flex-col gap-2">
      <Part title="RSI 14">
        {indicators.rsi.map((rsi) => {
          const [mark, tone] = rsiMark(rsi.value);
          return (
            <Row
              key={rsi.timeframe}
              caption={rsiCaptions[rsi.timeframe] ?? `RSI ${rsi.timeframe}`}
              value={none(rsi.value) ? '—' : Number(rsi.value).toFixed(1)}
              tone={tone}
              note={mark}
            />
          );
        })}
      </Part>
      <Part title="Скользящие средние, день">
        {(
          [
            ['SMA 50', indicators.sma50],
            ['SMA 200', indicators.sma200],
          ] as const
        ).map(([caption, average]) => (
          <Row
            key={caption}
            caption={caption}
            value={average ? changeText(average.distance, 1) : '—'}
            tone={average ? signTone(average.distance) : 'text-text'}
            note={average ? `${caption}: ${priceWords(average.value)}` : undefined}
          />
        ))}
        <Row caption="Порядок" value={order?.[0] ?? '—'} tone={order?.[2]} note={order?.[1]} />
      </Part>
      {btc && (
        <Part title="К биткоину">
          <Row
            caption="К BTC за 7 д"
            value={pointsText(btc.change7d)}
            tone={signTone(btc.change7d)}
            note={against(btc.change7d)}
          />
          <Row
            caption="К BTC за 30 д"
            value={pointsText(btc.change30d)}
            tone={signTone(btc.change30d)}
            note={against(btc.change30d)}
          />
          <Row
            caption="Корреляция, 30 д"
            value={none(btc.correlation) ? '—' : Number(btc.correlation).toFixed(2)}
            note={none(btc.beta) ? undefined : `бета ${Number(btc.beta).toFixed(2)}`}
          />
        </Part>
      )}
      <Part title="Волатильность">
        <Row
          caption="Волатильность, 30 д"
          value={
            none(indicators.volatility)
              ? '—'
              : `${(Number(indicators.volatility) * 100).toFixed(1)} %`
          }
          note="отклонение дневных изменений"
        />
      </Part>
    </div>
  );
}
