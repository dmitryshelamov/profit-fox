import { useStoredState } from '@/shared/ui/useStoredState';

import { defaultSet, readSet, type SetItem, setKey, storedSet } from './catalog';

/**
 * The set of the indicators of the chart, one for every pair, kept in the browser with the number of its form (spec
 * pair-indicators «Набор помнится в браузере»): a record that cannot be read gives the set by default.
 */
export function useIndicatorSet(): readonly [
  readonly SetItem[],
  (next: readonly SetItem[]) => void,
] {
  const [stored, setStored] = useStoredState<ReturnType<typeof storedSet>>(
    setKey,
    storedSet(defaultSet()),
    (value) => {
      const items = readSet(value);
      return items === undefined ? undefined : storedSet(items);
    },
  );
  return [stored.items, (next) => setStored(storedSet(next))];
}
