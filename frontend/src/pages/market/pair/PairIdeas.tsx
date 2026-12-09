import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useEffect } from 'react';

import { type IdeaChoices, listPairIdeas } from '@/api/ideas';
import { IdeaChoiceRow, storedIdeaChoices } from '@/pages/ideas/IdeaChoices';
import { pairColumns } from '@/pages/ideas/ideaColumns';
import { SectionTitle } from '@/shared/ui/Page';
import { PagedTable } from '@/shared/ui/PagedTable';
import { Pager } from '@/shared/ui/Pager';
import { useListSettings } from '@/shared/ui/useListSettings';
import { useStoredState } from '@/shared/ui/useStoredState';

import { marketRefreshMs } from '../MarketPage';
import type { PairSearch } from './search';

/**
 * The ideas of a pair for its table (spec market-overview «Идеи пары»): the page of the address with the sort, the size
 * of a page and the choices kept in the browser. Led to an idea without a page in the address, it asks the page that idea
 * is on and puts it in the address (task 18.22).
 */
export function usePairIdeas({
  symbol,
  idea,
  page,
  onSearch,
}: {
  readonly symbol: string;
  readonly idea: string | null;
  readonly page: number | undefined;
  readonly onSearch: (change: PairSearch) => void;
}) {
  const list = useListSettings('pair-ideas', { field: 'moment', descending: true });
  // One set of choices for the ideas of every pair, kept in the browser.
  const [choices, setChoices] = useStoredState<IdeaChoices>(
    'profit-fox.choices.pair-ideas',
    {},
    storedIdeaChoices,
  );
  // Led to an idea without a page in the address, the table asks the page that idea is on (task 18.22).
  const around = page === undefined && idea !== null ? idea : undefined;
  const ideas = useQuery({
    queryKey: ['pair-ideas', symbol, list.sort, page ?? 1, list.pageSize, choices, around],
    queryFn: () =>
      listPairIdeas(
        symbol,
        { sort: list.sort, page: page ?? 1, pageSize: list.pageSize },
        choices,
        around !== undefined ? { idea: around } : {},
      ),
    placeholderData: keepPreviousData,
    refetchInterval: marketRefreshMs,
  });
  // Only the answer to the request with the idea tells its page (task 19.10): the page shown before it, kept on the screen
  // while that request goes, is not that of the idea.
  const placeholder = ideas.isPlaceholderData;
  useEffect(() => {
    if (
      around !== undefined &&
      !placeholder &&
      ideas.data !== undefined &&
      Number(ideas.data.page) > 1
    ) {
      onSearch({ page: Number(ideas.data.page) });
    }
  }, [around, placeholder, ideas.data, onSearch]);

  return { list, choices, setChoices, ideas };
}

export type PairIdeasState = ReturnType<typeof usePairIdeas>;

/**
 * The table of the ideas of a pair (spec market-overview «Идеи пары»): pages, a sort by any column and the choices of the
 * strategy, the timeframe, the side, the label and the state. A click on a row chooses its idea; on the chosen row, takes
 * the choice off.
 */
export function PairIdeas({
  state,
  idea,
  page,
  onSearch,
}: {
  readonly state: PairIdeasState;
  readonly idea: string | null;
  readonly page: number | undefined;
  readonly onSearch: (change: PairSearch) => void;
}) {
  const { list, choices, setChoices, ideas } = state;
  const shownPage = page ?? Number(ideas.data?.page ?? 1);
  const rows = ideas.data?.items ?? [];
  const nothing =
    ideas.data !== undefined &&
    Number(ideas.data.total) === 0 &&
    Object.values(choices).every((value) => !value);

  return (
    <section aria-label="Идеи пары" className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <SectionTitle title="Идеи пары" count={ideas.data ? Number(ideas.data.total) : undefined} />
        {!nothing && (
          <IdeaChoiceRow
            kind="pair"
            choices={choices}
            onChange={(next) => {
              setChoices(next);
              onSearch({ page: 1 });
            }}
          />
        )}
      </div>
      {ideas.isError && (
        <p role="alert" className="text-err">
          {ideas.error.message}
        </p>
      )}
      {nothing ? (
        <p className="rounded-[10px] border border-dashed border-line bg-panel px-6 py-10 text-center text-muted">
          Идей по этой паре ещё не было.
        </p>
      ) : (
        ideas.data && (
          <>
            <PagedTable
              label="Идеи пары"
              columns={pairColumns}
              dense
              rows={rows}
              sort={list.sort}
              selected={idea}
              rowKey={(item) => item.id}
              rowLabel={(item) =>
                `${item.strategy} ${item.timeframe} ${item.state === 'open' ? 'открыта' : 'закрыта'} ${item.id}`
              }
              onSort={(sort) => {
                list.setSort(sort);
                onSearch({ page: 1 });
              }}
              // The chosen row clicked again takes the choice off (task 2.3).
              onOpen={(item) => onSearch({ idea: item.id === idea ? undefined : item.id })}
            />
            <Pager
              total={Number(ideas.data.total)}
              page={shownPage}
              pageSize={list.pageSize}
              onPage={(next) => onSearch({ page: next })}
              onPageSize={(size) => {
                list.setPageSize(size);
                onSearch({ page: 1 });
              }}
            />
          </>
        )
      )}
    </section>
  );
}
