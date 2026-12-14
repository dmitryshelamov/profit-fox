import type { PumpBadge as Pump } from '@/api/market';
import { Badge } from '@/shared/ui/Badge';

import { momentText, pumpBadgeText, pumpSinceText } from './format';

/**
 * The last fresh event of the pump of a pair in its row (change add-pump-events, design.md, decisions 12 and 13): «🚀 +34 % ·
 * 12 мин» in the color of an event, its age counted from the snapshot of the row; the hint tells the time of the event,
 * its price and the change of the price since. Nothing without an event.
 */
export function PumpBadge({
  pump,
  price,
  at,
}: {
  readonly pump: Pump | null | undefined;
  /** The price of the pair now. */
  readonly price: number | string | null | undefined;
  /** The moment of the snapshot of the row, in milliseconds. */
  readonly at: number | string | null | undefined;
}) {
  if (pump == null) {
    return null;
  }

  const moment = Number(pump.moment);
  const hint = [momentText(moment), `цена ${Number(pump.price)}`, pumpSinceText(pump.price, price)]
    .filter((part) => part !== '')
    .join(' · ');
  return (
    <Badge mono tone="event" title={hint}>
      {pumpBadgeText(Number(pump.rise), Math.max(0, Number(at ?? moment) - moment))}
    </Badge>
  );
}
