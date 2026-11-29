// Record numbers and step IDs never break at their hyphen (wave 5): "DEC-0206" or "S-17" stays on one line
// when the text around it wraps. A browser may break a line after any hyphen, so the shared text blocks (links, rows,
// page headers and panels) wrap each ID in a span that does not wrap. The text and what a screen reader hears do not
// change.
import type { ReactNode } from 'react';

// A record number or a step ID: capital letters (and digits after the first letter), a hyphen, digits, and for a step
// an optional point and digits. DEC-0206, IR-0112, CR-0042, S-02, S-23.14, UC-01. A date (2026-11-27) starts with a
// digit, so it never matches.
const ID = /\b[A-Z][A-Z0-9]{0,5}-\d+(?:\.\d+)?\b/g;

export interface TextPart {
  text: string;
  id: boolean;
}

// The text in parts, each ID a part of its own. Text with no ID is one part.
export function splitIds(text: string): TextPart[] {
  const parts: TextPart[] = [];
  let last = 0;
  for (const match of text.matchAll(ID)) {
    const at = match.index ?? 0;
    if (at > last) parts.push({ text: text.slice(last, at), id: false });
    parts.push({ text: match[0], id: true });
    last = at + match[0].length;
  }
  if (last < text.length || !parts.length) parts.push({ text: text.slice(last), id: false });
  return parts;
}

// The text with each ID kept whole. Text with no ID comes back as it was, so a caller may pass any string.
export function keepIds(text: string): ReactNode {
  const parts = splitIds(text);
  if (parts.length === 1 && !parts[0].id) return text;
  return parts.map((p, i) => (p.id ? <span key={i} className="whitespace-nowrap">{p.text}</span> : p.text));
}

// The same for a slot that takes any node: a string is kept whole at its IDs, anything else is left as it is.
export function keepIdsIn(node: ReactNode): ReactNode {
  return typeof node === 'string' ? keepIds(node) : node;
}
