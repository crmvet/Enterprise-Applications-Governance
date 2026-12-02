// Types of a11y-rules.mjs, for src/app/a11yRules.test.ts and the end-to-end suite (the typecheck reads this file next
// to the script).
export type RuleId = 'label-in-name' | 'target-size';

export interface RuleIssue {
  rule: RuleId;
  target: string;
  detail: string;
}

export interface RuleResult {
  issues: RuleIssue[];
  checked: { names: number; targets: number };
  missing?: true;
}

export interface Box {
  left: number;
  top: number;
  width: number;
  height: number;
}

export interface TargetBox {
  target: string;
  box: Box;
  inline: boolean;
  within?: number[];
  layer?: number;
}

// The part of a page the rules read. The browser passes its own; the unit tests pass a fake page.
export interface RuleNode {
  nodeType: number;
  nodeValue?: string | null;
  tagName?: string;
  id?: string;
  parentElement: RuleNode | null;
  childNodes: ArrayLike<RuleNode>;
  getAttribute(name: string): string | null;
  hasAttribute(name: string): boolean;
}

export interface RuleStyle {
  display: string;
  visibility: string;
  overflowX: string;
  overflowY: string;
  position?: string;
}

export interface RuleEnv {
  style(el: RuleNode): RuleStyle;
  rect(el: RuleNode): Box;
  byId(id: string): RuleNode | null;
  all(root: RuleNode): Iterable<RuleNode> | ArrayLike<RuleNode>;
}

export function words(text: string | null | undefined): string[];
export function labelInName(visible: string, name: string): boolean | null;
export function targetIssues(targets: TargetBox[]): RuleIssue[];
export function visibleText(el: RuleNode, env: RuleEnv): string;
export function checkLabelInName(root: RuleNode, env: RuleEnv): { issues: RuleIssue[]; checked: number };
export function checkTargetSize(root: RuleNode, env: RuleEnv): { issues: RuleIssue[]; checked: number };
export function checkRoot(root: RuleNode, env: RuleEnv): RuleResult;
export function makeRules(): unknown;
export const RULE_TITLES: Readonly<Record<RuleId, string>>;
export function pageRulesSource(scope: 'page' | 'sheet'): string;
