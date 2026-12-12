import {
  CandlestickSeries,
  ColorType,
  createChart,
  createSeriesMarkers,
  type IChartApi,
  type ISeriesApi,
  type ISeriesMarkersPluginApi,
  LineSeries,
  type LogicalRange,
  type Time,
  type UTCTimestamp,
} from 'lightweight-charts';
import { useEffect, useRef, useState } from 'react';

import type {
  BookCandle,
  BookWall,
  ChartCandle,
  ChartPoint,
  LiquidationCandle,
  LiveCandle,
  PumpEvent,
} from '@/api/market';
import { chartColors } from '@/preview/CandleChart';
import { crosshairTime, timeTick } from '@/preview/chartFormat';
import { Button } from '@/shared/ui/Button';

import type { ChartBookMap, ChartWalls, InterestPoint, RatePoint } from './chartDrawing';
import { chartMarkers, drawLines, type MadeLine, redrawLines } from './chartIdeas';
import {
  givePanels,
  liveOnPanels,
  type MadePanel,
  panelName,
  panelsOf,
  relabelPanels,
  syncPanels,
} from './chartPanels';
import { defaultSet, type SetItem } from './indicators/catalog';
import { bookDigits } from './pair/bookFormat';
import { WallCard, wallCardHeight, wallCardWidth } from './pair/WallCard';
import {
  chartHeightOf,
  type IdeaLine,
  type IdeaMark,
  minMoveOf,
  panelPixels,
  paneStretch,
  pumpMarkPrefix,
  pumpMarks,
  rightRoom,
  scalePrice,
} from './pairSeries';

export { highPayment } from './chartPanels';

/** How close to the left edge, in bars, the chart asks for the page before. */
export const edgeBars = 10;

/** No events of the pump: one array, so the marks are not drawn again on every render. */
const noPumps: readonly PumpEvent[] = [];

/** What a panel tells in its place: a failure with «Повторить», or why it has nothing to draw. */
export interface PanelNote {
  readonly text: string;
  /** The name of the alert of a failure. */
  readonly label?: string;
  readonly retry?: () => void;
}

const noNotes: Readonly<Record<string, PanelNote>> = {};
const noPoints: readonly ChartPoint[] = [];
const noLiquidations: readonly LiquidationCandle[] = [];
const noBook: readonly BookCandle[] = [];
const noWalls: ChartWalls = { threshold: null, items: [], hideCancelled: false };
const noMap: ChartBookMap = { step: 0.001, keptDays: 0, timeframe: '', columns: [] };

/** The set by default: one array, so the panels are not laid out again on every render. */
const defaultIndicators: readonly SetItem[] = defaultSet();

interface Drawn {
  readonly chart: IChartApi;
  readonly candles: ISeriesApi<'Candlestick'>;
  /** The panels under the candles, by the set of indicators in its order (change redesign-pair-page). */
  panels: MadePanel[];
  /** The empty points of the time scale after the last candle up to the term of the open ideas (task 20.2). */
  readonly slots: ISeriesApi<'Line'>;
  readonly markers: ISeriesMarkersPluginApi<Time>;
}

/**
 * The lines of the open ideas drawn on a chart: which lines they are (`set`, the idea and the kind of each), their points
 * and labels as last given (`key`), and their series (task 21.1).
 */
interface Made {
  readonly chart: IChartApi;
  readonly set: string;
  key: string;
  readonly lines: readonly MadeLine[];
}

/**
 * The last candle the lines of the open ideas were laid out after, and where the right edge of the range in view is meant
 * to stand (task 23.1): `distance` bars past that candle, `bars` in view. The library applies a right edge asked for on
 * the next frame, so while one `waits` the range it shows is not the one it will show. `seen` is the distance the library
 * itself showed after the chart was last given data or drew what it was asked: a range moved since is the user's.
 */
interface Laid {
  readonly chart: IChartApi;
  readonly last: number | string | undefined;
  distance: number | null;
  bars: number;
  waits: boolean;
  seen: number | null;
}

const seconds = (ms: number | string) => (Number(ms) / 1000) as UTCTimestamp;

/** How far the right edge of the range in view stands past the last candle laid out, in bars, when it can be told. */
function distanceOf(chart: IChartApi, laid: Laid): { distance: number; bars: number } | null {
  const scale = chart.timeScale();
  const view = scale.getVisibleLogicalRange();
  const index = laid.last === undefined ? null : scale.timeToIndex(seconds(laid.last), false);
  return view === null || index === null
    ? null
    : { distance: view.to - index, bars: view.to - view.from };
}

/**
 * The chart of a pair (spec market-overview «График пары», «Живая свеча», «Идеи на графике», «OI и фандинг под
 * графиком»): the candles with the live one updated in place, the marks of the ideas, the lines of the chosen open idea,
 * and under the candles the panels of the set of indicators on the same time scale (change redesign-pair-page), each
 * with its name and last value and a button that takes it off. Scrolled to its left edge it asks for the page before by
 * `onEdge` and keeps the part in view when the page comes. A share of MOEX (change add-moex-shares) is given only the
 * indicators it has; its candles stand one after another without room for the nights and the weekends.
 */
export function PairChart({
  share = false,
  indicators = defaultIndicators,
  onRemove,
  panelNotes = noNotes,
  longShort = noPoints,
  liquidations = noLiquidations,
  fundingRate = noPoints,
  orderBook = noBook,
  walls = noWalls,
  bookMap = noMap,
  symbol = '',
  candles,
  live,
  interest,
  funding,
  marks,
  selected,
  lines,
  pumps = noPumps,
  onEdge,
  onPick,
  timeframe,
}: {
  /** Whether it is the chart of a share of MOEX: its candles are higher. */
  readonly share?: boolean;
  /** The indicators on the chart in their order: those with a panel of their data are drawn under the candles. */
  readonly indicators?: readonly SetItem[];
  /** Takes the indicator of the key off the set: the button in the corner of its panel. */
  readonly onRemove?: (key: string) => void;
  /**
   * What a panel of data tells in its place, by the id of its indicator: a read that failed, with «Повторить» and the name
   * of its alert (spec pair-indicators «Панель без данных»), or why it has nothing to draw.
   */
  readonly panelNotes?: Readonly<Record<string, PanelNote>>;
  /** The share of longs of the accounts of the candles, fractions (change redesign-pair-page). */
  readonly longShort?: readonly ChartPoint[];
  /** The liquidations of longs and shorts of the candles in USDT (change redesign-pair-page). */
  readonly liquidations?: readonly LiquidationCandle[];
  /** The predicted funding rate of the candles, fractions (change redesign-pair-page). */
  readonly fundingRate?: readonly RatePoint[];
  /** The book of the candles, a row a candle with minutes (change add-pair-order-book). */
  readonly orderBook?: readonly BookCandle[];
  /** The walls over the candles and their choices (change add-pair-order-book). */
  readonly walls?: ChartWalls;
  /** The map of the book behind the candles (change add-pair-order-book). */
  readonly bookMap?: ChartBookMap;
  /** The pair, written on the card of a wall. */
  readonly symbol?: string;
  readonly candles: readonly ChartCandle[];
  readonly live: LiveCandle | null;
  readonly interest: readonly InterestPoint[];
  readonly funding: readonly ChartPoint[];
  readonly marks: readonly IdeaMark[];
  readonly selected: string | null;
  /** The lines of the open ideas: entry, stop and target from the candle of the entry to that of the term. */
  readonly lines: readonly IdeaLine[];
  /** The events of the pump of the pair (change add-pump-events): marked over their candles while no idea is chosen. */
  readonly pumps?: readonly PumpEvent[];
  readonly onEdge: () => void;
  readonly onPick: (id: string) => void;
  /** The timeframe of the candles: the room to the right of the last one is counted in its bars. */
  readonly timeframe: string;
}) {
  const container = useRef<HTMLDivElement>(null);
  const drawn = useRef<Drawn | null>(null);
  // The candles on the screen, by the open times of the first and the last (second review, finding K).
  const visible = useRef<{ from: number; to: number } | null>(null);
  const data = {
    candles,
    live,
    interest,
    funding,
    longShort,
    liquidations,
    fundingRate,
    orderBook,
    walls,
    bookMap,
    timeframe,
    visible: visible.current,
  };
  const latest = useRef({ marks, onEdge, onPick, indicators, data });
  latest.current = { marks, onEdge, onPick, indicators, data };
  const shown = useRef<{ first: number | null; count: number }>({ first: null, count: 0 });
  // The room to the right of the last candle the time scale of the chart was last given (task 20.1).
  const offset = useRef<{ chart: IChartApi; value: number } | null>(null);
  // The lines drawn and the slots given: drawn again only when they change, not on every candle (task 20.2).
  const made = useRef<Made | null>(null);
  const slotsGiven = useRef<{ chart: IChartApi; key: string } | null>(null);
  // The last candle the lines were laid out after and how far past it the right edge is meant to stand: the candles closed
  // since move the range in view with them when that candle was in it (tasks 22.1, 23.1).
  const laidOut = useRef<Laid | null>(null);

  useEffect(() => {
    if (container.current === null) {
      return;
    }

    const chart = createChart(container.current, {
      autoSize: true,
      layout: {
        background: { type: ColorType.Solid, color: chartColors.background },
        textColor: chartColors.text,
      },
      grid: { vertLines: { color: chartColors.grid }, horzLines: { color: chartColors.grid } },
      // No price formatter for the whole chart: it would stand over the formats of the series (task 19.14).
      // The scale and the crosshair in the zone of the browser (task 3.4): the data stay in seconds of UTC.
      localization: { locale: 'ru-RU', timeFormatter: crosshairTime },
      timeScale: { timeVisible: true, secondsVisible: false, tickMarkFormatter: timeTick },
    });
    const series = chart.addSeries(CandlestickSeries, {
      upColor: chartColors.up,
      downColor: chartColors.down,
      borderVisible: false,
      wickUpColor: chartColors.up,
      wickDownColor: chartColors.down,
      priceFormat: { type: 'custom', formatter: scalePrice, minMove: minMoveOf(undefined) },
    });
    // Nothing to draw: only the empty points of the time scale the lines of the open ideas end on (task 20.2).
    const slotsSeries = chart.addSeries(LineSeries, {
      visible: false,
      lastValueVisible: false,
      priceLineVisible: false,
    });

    const click = (param: { time?: Time; hoveredObjectId?: unknown }) => {
      // A mark of the pump chooses nothing (change add-pump-events, design.md, decision 12).
      if (
        typeof param.hoveredObjectId === 'string' &&
        param.hoveredObjectId.startsWith(pumpMarkPrefix)
      ) {
        return;
      }

      const mark = latest.current.marks.find(
        (candidate) => candidate.time / 1000 === Number(param.time),
      );
      if (mark !== undefined) {
        latest.current.onPick(mark.id);
      }
    };
    const scroll = (range: LogicalRange | null) => {
      // The candles on the screen (reviews 2 and 3, findings K and M): the words of the panels of the book count them. The
      // times come from the time scale, the live candle among them, not from the indices of the closed candles.
      const times = range === null ? null : chart.timeScale().getVisibleRange();
      visible.current =
        times === null ? null : { from: Number(times.from) * 1000, to: Number(times.to) * 1000 };
      if (drawn.current !== null) {
        latest.current.data = { ...latest.current.data, visible: visible.current };
        relabelPanels(drawn.current.panels, latest.current.data);
      }

      if (range !== null && range.from < edgeBars) {
        latest.current.onEdge();
      }
    };
    const move = (param: { point?: { x: number; y: number } }) => {
      const point = param.point;
      const found =
        point === undefined
          ? null
          : (drawn.current?.panels
              .map((panel) => panel.made.hit?.(point.x, point.y) ?? null)
              .find((wall) => wall !== null) ?? null);
      setHovered(found === null || point === undefined ? null : { wall: found.wall, ...point });
    };
    chart.subscribeClick(click);
    chart.subscribeCrosshairMove(move);
    chart.timeScale().subscribeVisibleLogicalRangeChange(scroll);
    drawn.current = {
      chart,
      candles: series,
      panels: syncPanels(chart, [], latest.current.indicators, share),
      slots: slotsSeries,
      markers: createSeriesMarkers(series, []),
    };

    return () => {
      drawn.current = null;
      chart.unsubscribeClick(click);
      chart.unsubscribeCrosshairMove(move);
      chart.timeScale().unsubscribeVisibleLogicalRangeChange(scroll);
      chart.remove();
    };
    // A share and a pair are other charts: the page makes the chart again when one becomes the other.
  }, []);

  // The indicators follow the set (change redesign-pair-page): put on, taken off, laid in its order, made again with
  // other parameters, the chart staying.
  const setKey = JSON.stringify(indicators);
  useEffect(() => {
    const current = drawn.current;
    if (current === null) {
      return;
    }

    current.panels = syncPanels(current.chart, current.panels, latest.current.indicators, share);
    givePanels(current.panels, latest.current.data);
  }, [setKey, share]);

  // Before this render gives the chart anything (task 23.1): a range in view moved since the library last showed one is
  // the user's, who scrolled or zoomed, and the right edge is meant to stand where they left it. A range the library moved
  // itself on new data is not: when candles go past the end of the lines it follows them, and the lines follow them too.
  useEffect(() => {
    const current = drawn.current;
    const laid = laidOut.current;
    if (current === null || laid === null || laid.chart !== current.chart || laid.waits) {
      return;
    }

    const now = distanceOf(current.chart, laid);
    if (now === null) {
      return;
    }

    laid.distance =
      laid.distance === null || laid.seen === null
        ? now.distance
        : laid.distance + now.distance - laid.seen;
    laid.bars = now.bars;
    laid.seen = now.distance;
  });

  // A page before the shown candles keeps the part in view: the logical range moves by the candles added on the left.
  useEffect(() => {
    const current = drawn.current;
    if (current === null) {
      return;
    }

    const first = candles.length > 0 ? Number(candles[0]!.openTime) : null;
    const before = shown.current;
    const added =
      before.first !== null && first !== null && first < before.first
        ? candles.length - before.count
        : 0;
    const range = current.chart.timeScale().getVisibleLogicalRange();
    const last = candles.at(-1);
    current.candles.applyOptions({
      priceFormat: {
        type: 'custom',
        formatter: scalePrice,
        minMove: minMoveOf(last === undefined ? undefined : Number(last.close)),
      },
    });
    current.candles.setData(
      candles.map((candle) => ({
        time: seconds(candle.openTime),
        open: Number(candle.open),
        high: Number(candle.high),
        low: Number(candle.low),
        close: Number(candle.close),
      })),
    );
    givePanels(current.panels, latest.current.data);
    if (added > 0 && range !== null) {
      current.chart
        .timeScale()
        .setVisibleLogicalRange({ from: range.from + added, to: range.to + added });
    }

    shown.current = { first, count: candles.length };
  }, [candles]);

  // The live candle goes into its place without drawing the others again.
  useEffect(() => {
    if (live !== null && drawn.current !== null && candles.length > 0) {
      drawn.current.candles.update({
        time: seconds(live.openTime),
        open: Number(live.open),
        high: Number(live.high),
        low: Number(live.low),
        close: Number(live.close),
      });
      liveOnPanels(drawn.current.panels, live, latest.current.data);
    }
  }, [live, candles.length]);

  useEffect(() => {
    if (drawn.current !== null) {
      givePanels(drawn.current.panels, latest.current.data);
    }
  }, [interest, funding, longShort, liquidations, fundingRate, orderBook, walls, bookMap]);
  // The card of the wall under the cursor (spec pair-indicators «Карточка стены»).
  const [hovered, setHovered] = useState<{
    readonly wall: BookWall;
    readonly x: number;
    readonly y: number;
  } | null>(null);

  // The open time of the live candle, not the candle itself: its marks are set again when it steps to a new candle, not on
  // every tick of its price.
  const liveOpenTime = live === null ? null : Number(live.openTime);
  useEffect(() => {
    // The marks of the pump stand with those of the ideas while no idea is chosen (change add-pump-events): over their
    // candle — the live one too, for a fresh event —, square, in the color of an event; with an idea chosen only its marks
    // are drawn.
    drawn.current?.markers.setMarkers(
      chartMarkers(
        marks,
        selected,
        selected === null ? pumpMarks(pumps, timeframe, candles, liveOpenTime) : [],
      ),
    );
  }, [marks, selected, candles, pumps, timeframe, liveOpenTime]);

  // The lines of the open ideas (task 18.26): the entry, the stop and the target, each a line from the candle of the entry
  // to the candle of the term, no further than a third of the bars in view, with their labels to the right of their ends
  // and room for them to the right of the last candle (task 19.14). The end of the lines stands on the empty slot of its
  // term after the last candle (task 20.2). Lines and slots that did not change are not given again: every series taken
  // off or added moves the last point of the time scale, and the range in view with it. The series of the same lines are
  // kept and given their new points (task 21.1): the end of a line cut by a third of the bars in view moves with every
  // closed candle and every change of the zoom. The library keeps the range in view when the last bar moves right onto a
  // slot that was there, and when it moves left (a line made shorter, a line taken off) it takes the range with it, so
  // the range in view before the change is given back after it: where it was when the last candle was out of view, moved
  // by the candles closed since when it was in view, so the chart follows the live candle as it does without lines (task
  // 22.1). It is given back as the right edge, not as the range: the library applies both on the next frame, where a
  // range keeps the number of bars in view and a price scale grown or shrunk by a new price changes the spacing of the
  // bars and moves them; the right edge keeps the spacing as the library does without lines. Where it stands is counted
  // from the last candle, not read from the range (task 23.1): in a tab in the background the edge asked for at one candle
  // still waits when the next one closes, and candles past the end of the lines have already moved the range.
  useEffect(() => {
    const current = drawn.current;
    if (current === null) {
      return;
    }

    const scale = current.chart.timeScale();
    const view = scale.getVisibleLogicalRange();
    const lastTime = candles.at(-1)?.openTime;
    const room = rightRoom(
      lines,
      lastTime === undefined ? undefined : Number(lastTime),
      timeframe,
      view === null ? 150 : view.to - view.from,
      scale.options().barSpacing,
    );
    // Where the right edge is meant to stand before lines and slots change (task 23.1): past the last candle laid out by the
    // distance it had, not by the range in view, which the library has not applied yet while a right edge asked for waits
    // for a frame, and which it has already moved itself when the candles went past the end of the lines. The chart follows
    // the candles when the last candle laid out was in the range meant, the right edge as far past the new last candle.
    const last = lastTime === undefined ? null : scale.timeToIndex(seconds(lastTime), true);
    const laid = laidOut.current?.chart === current.chart ? laidOut.current : null;
    const laidIndex =
      laid?.last === undefined ? null : scale.timeToIndex(seconds(laid.last), false);
    const meant =
      laid !== null && laid.distance !== null && laidIndex !== null
        ? { last: laidIndex, to: laidIndex + laid.distance, bars: laid.bars }
        : view !== null && last !== null
          ? { last, to: view.to, bars: view.to - view.from }
          : null;
    const follows = meant !== null && meant.to - meant.bars <= meant.last && meant.last <= meant.to;
    let edge =
      meant === null ? null : follows && last !== null ? last + meant.to - meant.last : meant.to;

    let changed = false;
    const slotsKey = room.slots.join(',');
    if (slotsGiven.current?.chart !== current.chart || slotsGiven.current.key !== slotsKey) {
      current.slots.setData(room.slots.map((time) => ({ time: seconds(time) })));
      slotsGiven.current = { chart: current.chart, key: slotsKey };
      changed = true;
    }

    const linesKey = JSON.stringify(room.lines);
    const linesSet = room.lines.map((line) => `${line.id}:${line.kind}`).join(',');
    const before = made.current?.chart === current.chart ? made.current : null;
    const setChanged = before === null || before.set !== linesSet;
    if (setChanged) {
      before?.lines.forEach((line) => current.chart.removeSeries(line.series));
      made.current = {
        chart: current.chart,
        set: linesSet,
        key: linesKey,
        lines: drawLines(current.chart, room.lines),
      };
      changed = true;
    } else if (before.key !== linesKey) {
      redrawLines(before.lines, room.lines);
      before.key = linesKey;
      changed = true;
    }

    // The last bar of the time scale now: the right edge less the room past it. A right edge still waiting for a frame is
    // asked for again, data given meanwhile having moved the last bar under it.
    const now = scale.getVisibleLogicalRange();
    const base = now === null ? null : now.to - scale.scrollPosition();
    let asked = false;
    if ((changed || laid?.waits === true) && edge !== null && base !== null) {
      scale.scrollToPosition(edge - base, false);
      asked = true;
    }

    // The library scrolls to the right edge on every `rightOffset` it is given (task 20.1): a chart gets one when it has its
    // first candles, and later only when the lines came or went, the room changed and the last candle was in view — a page
    // loaded before, a closed candle or a change of the zoom leaves the range where it is (task 21.1). The last candle in
    // view before lines and slots changed, not the offset from the last bar: lines and slots added after the candles move
    // the last bar of the time scale (task 20.2), and the range the library shows right after a change is not the one it
    // shows on the next frame. The chart is compared too: under `StrictMode` it is drawn again with the refs kept.
    const given = offset.current?.chart === current.chart ? offset.current.value : null;
    if (lastTime !== undefined && room.offset !== given && (given === null || setChanged)) {
      if (given === null || meant === null || follows) {
        scale.applyOptions({ rightOffset: room.offset });
        offset.current = { chart: current.chart, value: room.offset };
        edge = base === null ? null : base + room.offset;
        asked = true;
      }
    }

    const record: Laid = {
      chart: current.chart,
      last: lastTime,
      distance: edge === null || last === null ? null : edge - last,
      bars: meant?.bars ?? (view === null ? 0 : view.to - view.from),
      waits: asked,
      seen: null,
    };
    laidOut.current = record;
    if (asked) {
      // Registered after the library's own frame, so it runs once the library drew what it was asked.
      requestAnimationFrame(() => {
        record.waits = false;
        const shown =
          drawn.current?.chart === record.chart ? distanceOf(record.chart, record) : null;
        record.seen = shown?.distance ?? null;
      });
    }
  }, [lines, candles, timeframe]);

  // After this render gave the chart its data (task 23.1): where the library itself shows the right edge, so a range moved
  // before the next render is told from one the library moved on the data given.
  useEffect(() => {
    const current = drawn.current;
    const laid = laidOut.current;
    if (current === null || laid === null || laid.chart !== current.chart || laid.waits) {
      return;
    }

    const now = distanceOf(current.chart, laid);
    laid.seen = now?.distance ?? null;
    if (now !== null) {
      laid.bars = now.bars;
    }
  });

  const onChart = panelsOf(indicators);
  const height = chartHeightOf(onChart.length, share);
  const candlesStretch = share ? paneStretch.shareCandles : paneStretch.candles;
  return (
    <div className="relative w-full" style={{ height }}>
      <div ref={container} className="w-full" style={{ height }} data-testid="chart" />
      {hovered !== null && (
        <div
          className="absolute z-20"
          // Left of the cursor near the right edge and above the bottom edge: the chart cuts what stands past it.
          style={{
            left:
              hovered.x + 12 + wallCardWidth > (container.current?.clientWidth ?? Infinity)
                ? Math.max(0, hovered.x - 12 - wallCardWidth)
                : hovered.x + 12,
            top: Math.max(0, Math.min(hovered.y - 40, height - wallCardHeight)),
          }}
        >
          {/* The price to the digits of the prices of the walls, as the table of the tab «Стакан» writes them. */}
          <WallCard
            symbol={symbol}
            wall={hovered.wall}
            digits={bookDigits(walls.items.map((item) => item.wall.price))}
          />
        </div>
      )}
      {onChart.map((item, index) => (
        <div
          key={item.key}
          role="group"
          aria-label={`Панель «${panelName(item)}»`}
          className="pointer-events-none absolute right-24 left-2 z-10 flex items-start justify-end gap-3 pt-1"
          style={{ top: panelPixels * (candlesStretch + index), height: panelPixels }}
        >
          {panelNotes[item.id] !== undefined &&
            (() => {
              const note = panelNotes[item.id]!;
              return note.retry === undefined ? (
                <p className="mt-4 mr-auto text-[12px] text-muted">{note.text}</p>
              ) : (
                <p
                  role="alert"
                  aria-label={note.label}
                  className="pointer-events-auto mt-4 mr-auto flex items-center gap-2 text-[12px] text-err"
                >
                  {note.text}
                  <Button variant="ghost" size="sm" onClick={note.retry}>
                    Повторить
                  </Button>
                </p>
              );
            })()}
          {onRemove !== undefined && (
            <button
              type="button"
              aria-label={`Убрать панель «${panelName(item)}»`}
              title="Убрать панель"
              className="pointer-events-auto rounded px-1 text-[13px] leading-none text-muted hover:text-text"
              onClick={() => onRemove(item.key)}
            >
              ×
            </button>
          )}
        </div>
      ))}
    </div>
  );
}
