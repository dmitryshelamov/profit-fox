import type { ReactNode } from 'react';

import { NoData } from './NoData';

/** A block of the column: its title, what stands on its right, and its rows — or that it has no data. */
function ColumnBlock({
  title,
  children,
}: {
  readonly title: string;
  readonly children?: ReactNode;
}) {
  return (
    <section
      aria-label={title}
      className="flex min-w-0 flex-col gap-3 rounded-[10px] border border-line bg-panel px-4 py-3.5"
    >
      <h2 className="text-[13px] font-bold">{title}</h2>
      {children ?? <NoData />}
    </section>
  );
}

/**
 * The column right of the chart of a pair (spec pair-page-layout «Блоки правой колонки», mockup 34): «Сводка за 24 ч»,
 * «Ключевые уровни» and «Индикаторы сейчас», from the top; on a screen narrower than 1200 pixels it stands under the chart
 * with its blocks in a row («Узкий экран»). A block whose data did not come says so in its place and hides no other.
 *
 * The blocks get their numbers in their own groups of the change: the summary from the windows (task 4.9), the levels and
 * the indicators from their request (task 8.5). Until then each says that it has no data.
 */
export function PairColumn({ className = '' }: { readonly className?: string }) {
  return (
    <aside
      aria-label="Колонка пары"
      className={`grid grid-cols-3 content-start gap-4 min-[1200px]:grid-cols-1 ${className}`}
    >
      <ColumnBlock title="Сводка за 24 ч" />
      <ColumnBlock title="Ключевые уровни" />
      <ColumnBlock title="Индикаторы сейчас" />
    </aside>
  );
}
