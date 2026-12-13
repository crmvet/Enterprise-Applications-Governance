// Configured labels for keys that a tool returns without a label, such as dependencyTypeKey or targetStageKey.
// The page reads them once through get_configuration. If that read fails, the key is shown in plain words,
// so a label failure never blanks a panel.
import { useMemo } from 'react';
import { humanizeKey } from './format';
import { childRows, labelsOf, outcomesOf, type KeyedChoice, type Labels } from './configRows';
import { useListValueRows } from './reads';
import { dataOf, readFailed, useTool, type ToolState } from './toolClient';

export { inConfiguredOrder, labelsOf, type Labels } from './configRows';

// Whether a labels read has answered (loaded: ok or not) and whether it failed. Wave 9, W9-02: a chart that sorts or
// groups by a configured rank waits for loaded, so it never draws one order and then jumps to another.
export function labelsRead(state: ToolState<unknown>): { loaded: boolean; failed: boolean } {
  return { loaded: state.status === 'done', failed: readFailed(state) };
}

export function useLabels(entity: string): Labels & { failed: boolean; loaded: boolean } {
  // top 100: get_configuration pages at 25 rows by default, and an entity such as decision-right holds more, so a label
  // past the 25th row by key showed as its key in words ("Priority a"; product review 2026-11-24). The same input as
  // useConfigRows, so both share one read. The labels and the configured order are worked out by labelsOf.
  // failed: the read answered with an error. A label still reads in plain words then, but a figure worked out from a
  // configured field (a stage rank, a gate's stage) is not known, so its tile says "Not read" (fix round 3 of wave 5).
  const state = useTool('get_configuration', { entity, top: 100 });
  // loaded: the read has answered, ok or not (wave 9, W9-02).
  const data = dataOf(state);
  const { loaded, failed } = labelsRead(state);
  return useMemo(() => ({ ...labelsOf(data?.rows ?? []), failed, loaded }), [data, failed, loaded]);
}

// The values of one configured value list (C07 List Value rows "<list>/<value>"), such as change-result or confidence,
// in configured order. get_configuration returns them as rows of their own, never inside the value-list row.
export function useListValues(listKey: string): {
  options: KeyedChoice[];
  choices: { value: string; label: string }[];
  label: (key: string | null | undefined) => string;
  loading: boolean;
  loaded: boolean;
} {
  // Every page of the list values (wave 11: they hold more than one page), so a list late in key order is whole.
  const read = useListValueRows();
  return useMemo(() => {
    const options = childRows(read.rows, listKey);
    return {
      options,
      choices: options.map(o => ({ value: o.key, label: o.label })),
      label: (key: string | null | undefined) => (key ? options.find(o => o.key === key)?.label ?? humanizeKey(key) : 'Not set'),
      loading: read.loading,
      loaded: read.loaded,
    };
  }, [read, listKey]);
}

// The outcomes a decision type allows, from the configuration in force (C19 Decision Outcome rows "<type>/<outcome>"),
// and whether the type asks for the options considered.
export function useOutcomes(typeKey: string): { options: KeyedChoice[]; loading: boolean; needsOptions: boolean } {
  const outcomes = useTool('get_configuration', { entity: 'decision-outcome', top: 100 });
  const type = useTool('get_configuration', { entity: 'decision-type', keys: [typeKey] });
  const outcomeRows = dataOf(outcomes)?.rows;
  const typeRows = dataOf(type)?.rows;
  return useMemo(() => {
    const typeRow = typeRows?.find(r => r.key === typeKey);
    return {
      options: outcomesOf(outcomeRows ?? [], typeRow, typeKey),
      loading: outcomes.status === 'loading' || type.status === 'loading',
      needsOptions: typeRow?.fields.needsOptionsConsidered === true,
    };
  }, [outcomeRows, typeRows, typeKey, outcomes.status, type.status]);
}
