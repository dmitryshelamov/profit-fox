import {
  type IChartApi,
  type ISeriesApi,
  LineSeries,
  LineStyle,
  type UTCTimestamp,
} from 'lightweight-charts';

import { chartColors } from '@/preview/CandleChart';

import { LineLabels } from './lineLabels';
import {
  type IdeaLine,
  type IdeaMark,
  type LineLabel,
  lineLabels,
  type pumpMarks,
} from './pairSeries';

/**
 * The ideas and the events of the pump on the chart of a pair: the marks over and under the candles (spec market-overview
 * «Идеи на графике», change add-pump-events) and the lines of the open ideas with the labels at their ends (tasks 18.26,
 * 19.14, 20.2, 21.1).
 */

/** The colors of the lines of an open idea: the entry, the stop and the target. */
const lineColors: Record<IdeaLine['kind'], string> = {
  entry: chartColors.text,
  stop: chartColors.down,
  target: chartColors.up,
};

const seconds = (ms: number | string) => (Number(ms) / 1000) as UTCTimestamp;

/** A line of an open idea on the chart: its series and the labels written at its end. */
export interface MadeLine {
  readonly series: ISeriesApi<'Line'>;
  labels: LineLabels;
}

/**
 * The marks of the chart in the order of their time: those of the ideas, the chosen one lit, and those of the pump
 * (`pumpedMarks`, none while an idea is chosen) square over their candles in the color of an event.
 */
export function chartMarkers(
  marks: readonly IdeaMark[],
  selected: string | null,
  pumpedMarks: ReturnType<typeof pumpMarks>,
) {
  const pumped = pumpedMarks.map((mark) => ({
    id: mark.id,
    time: seconds(mark.time),
    position: 'aboveBar' as const,
    shape: 'square' as const,
    color: chartColors.pump,
    text: mark.text,
  }));
  const ideas = [...marks].map((mark) => ({
    time: seconds(mark.time),
    position: mark.side === 'short' ? ('aboveBar' as const) : ('belowBar' as const),
    shape:
      mark.kind === 'exit'
        ? ('circle' as const)
        : mark.side === 'short'
          ? ('arrowDown' as const)
          : ('arrowUp' as const),
    color:
      mark.id === selected
        ? chartColors.selected
        : mark.kind === 'exit'
          ? chartColors.exit
          : chartColors[mark.side === 'short' ? 'short' : 'long'],
    text: mark.text,
  }));
  return [...ideas, ...pumped].sort((a, b) => a.time - b.time);
}

/** The points of a line: from the candle of the entry to the slot of its end, one point when they are the same. */
function pointsOf(line: IdeaLine): { time: UTCTimestamp; value: number }[] {
  const points = [{ time: seconds(line.from), value: line.price }];
  if (line.to > line.from) {
    points.push({ time: seconds(line.to), value: line.price });
  }

  return points;
}

/** The labels a line writes at its end, of the labels of all the lines: its own, and the term at the end of the entry. */
function labelsOf(line: IdeaLine, labels: readonly LineLabel[]): LineLabels {
  return new LineLabels(
    line.title,
    labels.filter(
      (label) =>
        label.id === line.id &&
        (label.kind === line.kind || (label.kind === 'term' && line.kind === 'entry')),
    ),
    line.kind === 'entry' ? chartColors.text : lineColors[line.kind],
    labels,
  );
}

/**
 * The lines of the open ideas on the chart, each with the labels at its end: their places are laid out over the labels of
 * all the lines, so those of close levels move apart (task 20.2). The chart removed takes its lines with it (task 19.1).
 */
export function drawLines(chart: IChartApi, lines: readonly IdeaLine[]): MadeLine[] {
  const labels = lineLabels(lines);
  return lines.map((line) => {
    const series = chart.addSeries(LineSeries, {
      color: lineColors[line.kind],
      lineWidth: 1,
      lineStyle: LineStyle.Dashed,
      lastValueVisible: false,
      priceLineVisible: false,
      crosshairMarkerVisible: false,
    });
    series.setData(pointsOf(line));
    const written = labelsOf(line, labels);
    series.attachPrimitive(written);
    return { series, labels: written };
  });
}

/**
 * The same lines given their new points and labels (task 21.1): `made` and `lines` are of the same ideas and kinds in
 * the same order. The series stay on the chart; only their data and the labels at their ends change.
 */
export function redrawLines(made: readonly MadeLine[], lines: readonly IdeaLine[]): void {
  const labels = lineLabels(lines);
  made.forEach((drawnLine, index) => {
    const line = lines[index]!;
    drawnLine.series.setData(pointsOf(line));
    const written = labelsOf(line, labels);
    drawnLine.series.detachPrimitive(drawnLine.labels);
    drawnLine.series.attachPrimitive(written);
    drawnLine.labels = written;
  });
}
