import { useState } from 'react';

import { Button } from '@/shared/ui/Button';
import { Dialog } from '@/shared/ui/Dialog';

import {
  addIndicator,
  applyTemplate,
  refusalText,
  removeIndicator,
  type SetItem,
  templates,
} from './catalog';
import { ParamField } from './ParamField';
import {
  groups,
  type IndicatorEntry,
  type IndicatorGroup,
  laterWords,
  paramsOf,
  registry,
  titleOf,
} from './registry';

/** What the catalog lists: all its items, the templates, the items over the candles, or one group. */
type View = 'all' | 'templates' | 'chart' | IndicatorGroup;

/** The groups a share of MOEX has (spec pair-indicators «Каталог акции»): the volume and the technical indicators. */
const shareGroups: readonly IndicatorGroup[] = ['flow', 'technical'];

const placeWords = { chart: 'график', panel: 'панель' } as const;

/**
 * The window of the catalog of indicators (spec pair-indicators «Окно каталога», «Группы каталога», «Шаблоны», «Пункты
 * следующих кусков», «Каталог акции»; mockup 40): the search by name, the groups on the left, the items of the group
 * chosen on the right, each with its place and its state. An indicator put on or taken off changes the set at once, the
 * window staying open; one over a limit is not put on, and the window says which limit.
 */
export function Catalog({
  set,
  share,
  from = registry,
  onChange,
  onClose,
}: {
  readonly set: readonly SetItem[];
  /** Whether it is the catalog of a share of MOEX: only what a share has is offered. */
  readonly share: boolean;
  /** The registry the catalog lists: that of the page unless a test gives another. */
  readonly from?: readonly IndicatorEntry[];
  readonly onChange: (set: readonly SetItem[]) => void;
  readonly onClose: () => void;
}) {
  const [view, setView] = useState<View>('all');
  const [search, setSearch] = useState('');
  const [refusal, setRefusal] = useState<string | null>(null);

  const offered = from.filter((entry) => !share || entry.share);
  const shownGroups = groups.filter((group) => !share || shareGroups.includes(group.id));
  const text = search.trim().toLocaleLowerCase('ru');
  const found = (entry: IndicatorEntry) =>
    text === '' || entry.name.toLocaleLowerCase('ru').includes(text);
  const listed = (group: IndicatorGroup) =>
    offered.filter((entry) => entry.group === group && found(entry));
  const views: { readonly id: View; readonly name: string; readonly count: number }[] = [
    { id: 'all', name: 'Все', count: offered.length },
    { id: 'templates', name: 'Шаблоны', count: templates.length },
    {
      id: 'chart',
      name: 'На графике',
      count: offered.filter((entry) => entry.place === 'chart').length,
    },
  ];

  const add = (entry: IndicatorEntry) => {
    const result = addIndicator(set, entry.id, from);
    if ('refused' in result) {
      setRefusal(refusalText(result.refused, entry));
      return;
    }

    setRefusal(null);
    onChange(result.set);
  };
  const remove = (entry: IndicatorEntry) => {
    setRefusal(null);
    onChange(
      set
        .filter((item) => item.id === entry.id)
        .reduce<readonly SetItem[]>((rest, item) => removeIndicator(rest, item.key), set),
    );
  };

  const saveParam = (item: SetItem, name: string, value: number) => {
    setRefusal(null);
    onChange(
      set.map((other) =>
        other.key === item.key
          ? { ...other, params: { ...paramsOf(other, from), [name]: value } }
          : other,
      ),
    );
  };

  const row = (entry: IndicatorEntry) => {
    const copies = set.filter((item) => item.id === entry.id);
    const on = copies.length > 0;
    const repeats = (entry.repeat ?? 1) > 1;
    return (
      <div
        key={entry.id}
        role="listitem"
        aria-label={entry.name}
        className="flex flex-col border-t border-line/60 text-[13px]"
      >
        <div className="flex min-h-[30px] items-center gap-3 py-1">
          {/* A long name is seen whole, on a second line (defect 10 of the stand). */}
          <span className="min-w-0 flex-1 break-words">{entry.name}</span>
          <span className="w-14 text-[11px] text-muted">{placeWords[entry.place]}</span>
          <span className="flex w-[148px] items-center justify-end gap-1">
            {entry.later !== undefined ? (
              <span className="text-[11px] whitespace-nowrap text-muted">
                {laterWords[entry.later]}
              </span>
            ) : (
              <>
                {on && (
                  <>
                    <span className="text-[11px] font-semibold text-ok">включён</span>
                    <button
                      type="button"
                      aria-label={`Убрать «${entry.name}»`}
                      title="Убрать"
                      className="rounded px-1 leading-none text-muted hover:text-text"
                      onClick={() => remove(entry)}
                    >
                      ×
                    </button>
                  </>
                )}
                {/* An indicator that repeats is added again with other parameters, up to its count. */}
                {(!on || repeats) && (
                  <Button size="sm" onClick={() => add(entry)}>
                    Добавить
                  </Button>
                )}
              </>
            )}
          </span>
        </div>
        {/* Every copy on the chart with its parameters (spec «Параметры индикатора»). */}
        {(entry.params?.length ?? 0) > 0 &&
          copies.map((item) => {
            const params = paramsOf(item, from);
            const title = titleOf(item, from);
            return (
              <div
                key={item.key}
                role="group"
                aria-label={title}
                className="flex flex-wrap items-center gap-3 pb-1.5 pl-3"
              >
                {entry.params!.map((param) => (
                  <ParamField
                    key={`${item.key}:${param.name}:${params[param.name]}`}
                    param={param}
                    value={params[param.name]!}
                    onSave={(value) => saveParam(item, param.name, value)}
                  />
                ))}
                {repeats && (
                  <button
                    type="button"
                    aria-label={`Убрать «${title}»`}
                    title="Убрать"
                    className="rounded px-1 leading-none text-muted hover:text-text"
                    onClick={() => {
                      setRefusal(null);
                      onChange(removeIndicator(set, item.key));
                    }}
                  >
                    ×
                  </button>
                )}
              </div>
            );
          })}
      </div>
    );
  };

  const groupBlock = (group: { readonly id: IndicatorGroup; readonly name: string }) => {
    const entries = listed(group.id);
    return entries.length === 0 ? null : (
      <div key={group.id} className="mb-2 break-inside-avoid">
        <h3 className="pt-1 pb-1.5 text-[11px] font-semibold text-muted">{group.name}</h3>
        {entries.map(row)}
      </div>
    );
  };

  const items =
    view === 'all' ? (
      <div className="columns-2 gap-6">{shownGroups.map(groupBlock)}</div>
    ) : view === 'chart' ? (
      offered.filter((entry) => entry.place === 'chart' && found(entry)).map(row)
    ) : view === 'templates' ? null : (
      listed(view).map(row)
    );

  return (
    <Dialog
      label="Индикаторы"
      className="h-[min(760px,calc(100vh-4rem))] w-[1040px]"
      onClose={onClose}
    >
      <div className="flex items-center justify-between">
        <h2 className="text-base font-bold">Индикаторы</h2>
        <button
          type="button"
          aria-label="Закрыть"
          className="rounded px-1 text-lg leading-none text-muted hover:text-text"
          onClick={onClose}
        >
          ×
        </button>
      </div>
      <input
        type="search"
        aria-label="Поиск по названию"
        placeholder="Поиск по названию"
        value={search}
        onChange={(event) => setSearch(event.target.value)}
        className="h-9 rounded-md border border-line bg-panel-2 px-3 text-[13px] text-text outline-none placeholder:text-muted focus:border-accent"
      />
      <div className="grid min-h-0 flex-1 grid-cols-[190px_minmax(0,1fr)] gap-4">
        <nav
          aria-label="Группы каталога"
          className="flex flex-col gap-0.5 border-r border-line pr-2"
        >
          {[
            ...views,
            ...shownGroups.map((group) => ({
              ...group,
              count: offered.filter((entry) => entry.group === group.id).length,
            })),
          ].map((item, index) => (
            <button
              key={item.id}
              type="button"
              aria-pressed={view === item.id}
              className={`flex h-8 items-center justify-between rounded-md px-3 text-left text-[13px] ${view === item.id ? 'bg-panel-2 font-semibold text-text' : 'text-muted hover:text-text'} ${index === views.length ? 'mt-3 border-t border-line pt-3' : ''}`}
              onClick={() => setView(item.id)}
            >
              {item.name}
              <span className="font-mono text-[11px] text-faint">{item.count}</span>
            </button>
          ))}
        </nav>
        <div className="flex min-h-0 flex-col gap-3 overflow-y-auto pr-1">
          {(view === 'all' || view === 'templates') && text === '' && (
            <section aria-label="Шаблоны" className="flex flex-col gap-2">
              <h3 className="text-[11px] font-semibold text-muted">Шаблоны</h3>
              <div className="grid grid-cols-3 gap-3">
                {templates.map((template) => (
                  <button
                    key={template.id}
                    type="button"
                    className="flex flex-col gap-1 rounded-md border border-line bg-panel-2 px-3 py-2 text-left hover:border-accent"
                    onClick={() => {
                      setRefusal(null);
                      onChange(applyTemplate(template.id));
                    }}
                  >
                    <span className="text-[13px] font-semibold">{template.name}</span>
                    <span className="text-[11px] text-muted">
                      {template.items.map((item) => titleOf(item, from)).join(' · ')}
                    </span>
                  </button>
                ))}
              </div>
            </section>
          )}
          {view !== 'templates' && (
            <div role="list" aria-label="Пункты каталога">
              {items}
            </div>
          )}
          <p role="status" className="text-[12px] text-err empty:hidden">
            {refusal}
          </p>
          <p className="mt-auto text-[11px] text-muted">
            «после стакана», «после сделок», «после модели» — данные появятся со следующими кусками
            релиза · всего на графике не больше 8 панелей
          </p>
        </div>
      </div>
    </Dialog>
  );
}
