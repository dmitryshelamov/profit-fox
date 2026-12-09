import { setKey, storedSet } from '@/pages/market/indicators/catalog';
import { writeStored } from '@/preview/stored';

/** Keeps in the browser the set of indicators of the chart of a pair: these, in this order. */
export function putIndicators(...ids: string[]): void {
  writeStored(setKey, storedSet(ids.map((id) => ({ key: id, id }))));
}
