import { timeframes } from '@/preview/preview';
import { pageSearch } from '@/shared/ui/useListSettings';

/**
 * A tab under the chart of the page of a pair (change redesign-pair-page, spec pair-page-layout «Вкладки страницы пары»).
 * «Идеи» is the default and never stands in the address.
 */
export type PairTab = 'ideas' | 'windows' | 'liquidations' | 'book' | 'funding' | 'spot';

/** The tabs of the page of a pair in their order, and whether a share of MOEX has them (design.md, decision 12). */
export const pairTabs: readonly { value: PairTab; label: string; share: boolean }[] = [
  { value: 'ideas', label: 'Идеи', share: true },
  { value: 'windows', label: 'Окна', share: true },
  { value: 'liquidations', label: 'Ликвидации', share: false },
  // Change add-pair-order-book: «Стакан» between «Ликвидации» and «Фандинг», as on mockup 37.
  { value: 'book', label: 'Стакан', share: false },
  { value: 'funding', label: 'Фандинг', share: false },
  { value: 'spot', label: 'Спот и монета', share: false },
];

/** The address of the page of a pair: the timeframe of the chart, the chosen idea, the page of its ideas and the tab. */
export interface PairSearch {
  readonly timeframe?: string;
  readonly idea?: string;
  readonly page?: number;
  /** The tab open under the chart (design.md, decision 11): none for «Идеи», the default. */
  readonly tab?: Exclude<PairTab, 'ideas'>;
}

function isAddressTab(value: unknown): value is Exclude<PairTab, 'ideas'> {
  return pairTabs.some((tab) => tab.value !== 'ideas' && tab.value === value);
}

export function pairSearch(search: Record<string, unknown>): PairSearch {
  return {
    ...(typeof search.timeframe === 'string' &&
    (timeframes as readonly string[]).includes(search.timeframe)
      ? { timeframe: search.timeframe }
      : {}),
    ...(typeof search.idea === 'string' && search.idea !== '' ? { idea: search.idea } : {}),
    ...pageSearch(search),
    // A tab the page does not have opens «Идеи» (scenario «Неизвестная вкладка»).
    ...(isAddressTab(search.tab) ? { tab: search.tab } : {}),
  };
}

/** The address without the parts that are not set, so the first page and no idea leave nothing behind. */
export function clean(search: PairSearch): PairSearch {
  return Object.fromEntries(
    Object.entries(search).filter(
      ([key, value]) => value !== undefined && !(key === 'page' && value === 1),
    ),
  );
}
