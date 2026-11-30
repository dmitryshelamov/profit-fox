import type { InstrumentKind } from '@/api/market';
import { SelectField } from '@/shared/ui/SelectField';

import { instrumentKinds, isInstrumentKind, kindWords } from './useInstrumentKind';

/**
 * The list «Вид: все / крипта / акции Bybit / акции MOEX» above the tables of «Рынок», «Открытые» and «Журнал» (design.md,
 * decision 5; change add-moex-shares). A choice «акции» kept before is the value `stock`, now «акции Bybit».
 */
export function KindChoice({
  kind,
  onChange,
}: {
  readonly kind: InstrumentKind | undefined;
  readonly onChange: (kind: InstrumentKind | undefined) => void;
}) {
  return (
    <SelectField
      aria-label="Вид"
      className="w-[150px]"
      value={kind ?? ''}
      onChange={(event) =>
        onChange(isInstrumentKind(event.target.value) ? event.target.value : undefined)
      }
    >
      <option value="">Вид: все</option>
      {instrumentKinds.map((value) => (
        <option key={value} value={value}>
          {kindWords[value].many}
        </option>
      ))}
    </SelectField>
  );
}
