/**
 * What a block, a tile or a tab of the page of a pair shows in place of its numbers when its source gave none (spec
 * pair-page-layout «Блоки правой колонки», «Сбой одного источника»).
 */
export function NoData({ className = '' }: { readonly className?: string }) {
  return <p className={`text-[12px] text-muted ${className}`}>данных нет</p>;
}
