import type { ScannerState } from '@/api/ideas';

type Shares = NonNullable<ScannerState['shares']>;
type Warmup = Shares['warmup'][number];

/** The timeframes whose warm-up of shares got fewer candles than the depth asks (change add-moex-ideas). */
export function incompleteWarmup(shares: Shares | null | undefined): readonly Warmup[] {
  return (shares?.warmup ?? []).filter((item) => Number(item.received) < Number(item.needed));
}

/** What a short warm-up of shares costs: the nodes with a deeper window stay silent on this timeframe for now. */
export function warmupText(item: Warmup): string {
  return `${item.timeframe}: ${Number(item.received)} из ${Number(item.needed)} — узлы с окном глубже ${Number(item.received)} свечей на акциях пока молчат`;
}
