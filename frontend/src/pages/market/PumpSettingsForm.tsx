import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';

import type { RequestError } from '@/api/client';
import {
  type PumpSettings,
  pumpSettings,
  pumpSettingsKey,
  type PumpSettingsRequest,
  savePumpSettings,
} from '@/api/market';
import { Button } from '@/shared/ui/Button';
import { Switch } from '@/shared/ui/Switch';
import { TextField } from '@/shared/ui/TextField';

/** The five numbers of the form, by the names of the request. */
type Field = 'risePercent' | 'windowHours' | 'turnoverUsdt' | 'pauseHours' | 'shownHours';

const fields: readonly {
  readonly field: Field;
  readonly label: string;
  readonly whole: boolean;
}[] = [
  { field: 'risePercent', label: 'Рост, %', whole: false },
  { field: 'windowHours', label: 'Окно, ч', whole: true },
  { field: 'turnoverUsdt', label: 'Оборот за окно, USDT', whole: true },
  { field: 'pauseHours', label: 'Пауза, ч', whole: true },
  { field: 'shownHours', label: 'Срок показа, ч', whole: true },
];

/** A whole number of USDT in groups of three: `600 000`. */
function grouped(value: number): string {
  return String(value).replace(/\B(?=(\d{3})+(?!\d))/g, ' ');
}

function draftOf(settings: PumpSettings): Record<Field, string> {
  return {
    risePercent: String(settings.risePercent),
    windowHours: String(settings.windowHours),
    turnoverUsdt: grouped(Number(settings.turnoverUsdt)),
    pauseHours: String(settings.pauseHours),
    shownHours: String(settings.shownHours),
  };
}

/** The request of the form, or the fields that are not numbers — whole ones where the field takes only whole numbers. */
function requestOf(
  enabled: boolean,
  draft: Record<Field, string>,
): { request: PumpSettingsRequest; local: RequestError[] } {
  const local: RequestError[] = [];
  const values: Partial<Record<Field, number>> = {};
  for (const { field, whole } of fields) {
    const text = draft[field].replace(/\s/g, '').replace(',', '.');
    const number = Number(text);
    if (text === '' || !Number.isFinite(number)) {
      local.push({ code: 'NotANumber', field, reason: 'Введите число' });
    } else if (whole && !Number.isSafeInteger(number)) {
      local.push({ code: 'NotWhole', field, reason: 'Введите целое число' });
    } else {
      values[field] = number;
    }
  }

  return { request: { enabled, ...values } as PumpSettingsRequest, local };
}

/**
 * The block «Памп» of the tab «Настройки» of «Рынок» (change add-pump-events, design.md, decision 11; spec pump-events
 * «Вкладка „Настройки“ в „Рынке“»): the switch of the detector and its five numbers saved at once by «Сохранить», as the form
 * of «Риск» saves. The fields keep the text typed; a refusal stands at its field. A save drops the list of the pairs: a new
 * showing changes the column «Памп».
 */
export function PumpSettingsForm() {
  const settings = useQuery({ queryKey: pumpSettingsKey, queryFn: pumpSettings });
  if (settings.isError) {
    return (
      <p role="alert" className="text-err">
        Стенд не отдал настройки пампа: {settings.error.message}
      </p>
    );
  }

  return settings.data ? <PumpForm saved={settings.data} /> : null;
}

function PumpForm({ saved }: { readonly saved: PumpSettings }) {
  const client = useQueryClient();
  const [edits, setEdits] = useState<Partial<Record<Field, string>>>({});
  const [enabledEdit, setEnabledEdit] = useState<boolean | null>(null);
  const [errors, setErrors] = useState<readonly RequestError[]>([]);
  const [savedAt, setSavedAt] = useState<Date | null>(null);
  const base = draftOf(saved);
  const draft = { ...base, ...edits };
  const enabled = enabledEdit ?? saved.enabled;

  const save = useMutation({
    mutationFn: () => {
      const { request, local } = requestOf(enabled, draft);
      return local.length > 0
        ? Promise.resolve({ ok: false as const, errors: local })
        : savePumpSettings(request);
    },
    onSuccess: (result) => {
      if (result.ok) {
        client.setQueryData(pumpSettingsKey, result.value);
        // The showing may have changed the column «Памп» of the list (design.md, decision 11).
        void client.invalidateQueries({ queryKey: ['market'] });
        setEdits({});
        setEnabledEdit(null);
        setErrors([]);
        setSavedAt(new Date());
      } else {
        setErrors(result.errors);
        setSavedAt(null);
      }
    },
    onError: (failure) => {
      setErrors([{ code: 'Failed', reason: failure.message }]);
      setSavedAt(null);
    },
  });

  const edit = (field: Field, text: string) => {
    setEdits((old) => ({ ...old, [field]: text }));
    setErrors((old) => old.filter((error) => error.field !== field));
    setSavedAt(null);
  };
  const general = errors.filter((error) => !error.field).map((error) => error.reason);

  return (
    <form
      aria-label="Памп"
      className="flex flex-col gap-4 rounded-[10px] border border-line bg-panel px-6 py-5"
      onSubmit={(event) => {
        event.preventDefault();
        save.mutate();
      }}
    >
      <div className="flex flex-col gap-1">
        <h2 className="text-[15px] font-semibold">Памп</h2>
        <p className="text-xs text-muted">
          Событие на «Рынке» и отметка на графике пары: цена выросла не меньше порога за окно. Это
          не идея — входа, стопа и цели у события нет.
        </p>
      </div>
      <div className="flex items-center gap-3 text-[13px]">
        <Switch
          label="Детектор включён"
          checked={enabled}
          onChange={(checked) => {
            setEnabledEdit(checked);
            setSavedAt(null);
          }}
        />
        <span aria-hidden="true">{enabled ? 'Детектор включён' : 'Детектор выключен'}</span>
      </div>
      <div className="flex flex-wrap gap-4">
        {fields.map(({ field, label }) => {
          const reasons = errors.filter((error) => error.field === field).map((e) => e.reason);
          const id = `pump-${field}`;
          return (
            <div key={field} className="flex flex-col gap-1.5">
              <label htmlFor={id} className="text-xs text-muted">
                {label}
              </label>
              <TextField
                id={id}
                mono
                inputMode="decimal"
                autoComplete="off"
                value={draft[field]}
                aria-invalid={reasons.length > 0}
                aria-describedby={reasons.length > 0 ? `${id}-error` : undefined}
                className={`w-[176px] ${reasons.length > 0 ? 'border-err!' : ''}`}
                onChange={(event) => edit(field, event.target.value)}
              />
              {reasons.length > 0 && (
                <span id={`${id}-error`} role="alert" className="text-xs text-err">
                  {reasons.join('; ')}
                </span>
              )}
            </div>
          );
        })}
      </div>
      <div className="flex flex-col gap-1 text-xs">
        <p className="text-faint">
          Рост: по истории при 30 % — около 2 событий в день на все пары, при 20 % — около 5.
        </p>
        <p className="text-faint">
          Окно — от 1 до 24 часов. Оборот 0 — без условия оборота. Пауза — не чаще одного события на
          пару. Срок показа — сколько значок стоит в колонке «Памп».
        </p>
        <p className="text-muted">
          Новые значения действуют на следующие минуты, без перезапуска. Уже заведённые события не
          меняются.
        </p>
      </div>
      {general.length > 0 && (
        <p role="alert" className="rounded-md bg-err-bg px-3 py-2 text-xs text-err">
          {general.join('; ')}
        </p>
      )}
      <div className="flex items-center gap-4">
        <Button type="submit" variant="primary" disabled={save.isPending}>
          Сохранить
        </Button>
        {savedAt !== null && (
          <span role="status" className="text-xs text-muted">
            Сохранено {savedAt.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' })}
          </span>
        )}
      </div>
    </form>
  );
}
