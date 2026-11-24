/** User-visible product name (ADR-042). Technical identifiers stay "AgencyHub". */
export const PRODUCT_NAME = 'Yaka Yazılım';

/** Browser tab title for a page. */
export function pageTitle(page: string): string {
  return `${page} · ${PRODUCT_NAME}`;
}
