import type { BookWall } from '@/api/market';

/** The card of a wall under the cursor (change add-pair-order-book, spec pair-indicators «Карточка стены»). */
export function WallCard({ symbol, wall }: { readonly symbol: string; readonly wall: BookWall }) {
  return <div data-symbol={symbol} data-price={wall.price} />;
}
