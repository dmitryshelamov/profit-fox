/** A button of the row: pressed while its picture is on. */
export function Toggle({
  label,
  on,
  disabled = false,
  onClick,
}: {
  readonly label: string;
  readonly on: boolean;
  readonly disabled?: boolean;
  readonly onClick: () => void;
}) {
  return (
    <button
      type="button"
      aria-pressed={on}
      disabled={disabled}
      onClick={onClick}
      className={`rounded-full border px-3 py-1 text-[12px] disabled:opacity-40 ${on ? 'border-accent bg-panel-2 text-text' : 'border-line text-muted hover:text-text'}`}
    >
      {label}
    </button>
  );
}

/**
 * The row «На графике» over the chart (change add-pair-order-book, spec pair-indicators «Ряд «На графике»», mockup 43):
 * «Стены стакана» and «Карта стакана» put their items of the set on and off, «Снятые стены» hides and shows the walls
 * cancelled; a pressed button is lit.
 */
export function OnChartRow({
  walls,
  hideCancelled,
  map,
  mapReady,
  onWalls,
  onHideCancelled,
  onMap,
}: {
  readonly walls: boolean;
  readonly hideCancelled: boolean;
  readonly map: boolean;
  /** Whether the map can be put on: not before its piece. */
  readonly mapReady: boolean;
  readonly onWalls: () => void;
  readonly onHideCancelled: () => void;
  readonly onMap: () => void;
}) {
  return (
    <div
      role="group"
      aria-label="На графике"
      className="flex flex-wrap items-center gap-2 text-[12px]"
    >
      <span className="text-muted">На графике</span>
      {[
        { label: 'Стены стакана', on: walls, onClick: onWalls },
        { label: 'Снятые стены', on: !hideCancelled, onClick: onHideCancelled, disabled: !walls },
        { label: 'Карта стакана', on: map, onClick: onMap, disabled: !mapReady },
      ].map((item) => (
        <span key={item.label} className="contents">
          <Toggle {...item} />
        </span>
      ))}
    </div>
  );
}
