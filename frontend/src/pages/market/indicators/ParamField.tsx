import { useId, useState } from 'react';

import { fits, type IndicatorParam } from './registry';

/** What the catalog says at a field whose value is outside the bounds of its parameter. */
export function boundsText(param: IndicatorParam): string {
  return `${param.label} — ${param.whole ? 'целое число ' : ''}от ${param.min} до ${param.max}`;
}

/**
 * A parameter of an indicator in the catalog (spec pair-indicators «Параметры индикатора»): the value given is kept on
 * Enter or when the field is left, if it is within the bounds of the parameter; otherwise it is not kept, and the field
 * says the bounds.
 */
export function ParamField({
  param,
  value,
  onSave,
}: {
  readonly param: IndicatorParam;
  readonly value: number;
  readonly onSave: (value: number) => void;
}) {
  const [draft, setDraft] = useState(String(value));
  const [error, setError] = useState<string | null>(null);
  const errorId = useId();

  const commit = () => {
    const next = Number(draft.trim().replace(',', '.'));
    if (draft.trim() === '' || !fits(param, next)) {
      setError(boundsText(param));
      return;
    }

    setError(null);
    if (next !== value) {
      onSave(next);
    }
  };

  return (
    <span className="flex items-center gap-1.5 text-[11px] text-muted">
      {param.label}
      <input
        type="number"
        aria-label={param.label}
        aria-invalid={error !== null}
        aria-describedby={error === null ? undefined : errorId}
        value={draft}
        min={param.min}
        max={param.max}
        step={param.whole ? 1 : 'any'}
        onChange={(event) => setDraft(event.target.value)}
        onBlur={commit}
        onKeyDown={(event) => {
          if (event.key === 'Enter') {
            event.preventDefault();
            commit();
          }
        }}
        className={`h-6 w-16 rounded border bg-panel-2 px-1.5 font-mono text-[12px] text-text outline-none focus:border-accent ${error === null ? 'border-line' : 'border-err'}`}
      />
      {error !== null && (
        <span id={errorId} role="alert" className="text-err">
          {error}
        </span>
      )}
    </span>
  );
}
