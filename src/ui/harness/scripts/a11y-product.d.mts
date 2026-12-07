// Types of a11y-product.mjs, for the end-to-end suite (the typecheck reads this file next to the script).
export interface ProductIssue {
  rule: 'wide-table';
  target: string;
  detail: string;
}

export interface WideTableAllowance {
  path: string;
  target: string;
  reason: string;
}

export const WIDE_TABLE_RULE: 'wide-table';
export const WIDE_TABLE_MIN_WIDTH: number;
export const WIDE_TABLE_TITLE: string;
export const WIDE_TABLE_ALLOWED: readonly WideTableAllowance[];
export function wideTableHits(minWidth: number): ProductIssue[];
export function wideTableSource(): string;
export function allowedWideTable(pathname: string, target: string, allowed?: readonly WideTableAllowance[]): boolean;
