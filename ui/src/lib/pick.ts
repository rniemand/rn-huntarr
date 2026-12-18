// QUEUE-09/12: ticking rows in a song table. A click ticks or unticks one row; a shift-click does the same to every row
// between it and the last row clicked (in the order shown).
export function pickRows<K>(picked: Set<K>, order: K[], key: K, last: K | null, shift: boolean): Set<K> {
  const next = new Set(picked);
  const on = !next.has(key);
  const from = last === null ? -1 : order.indexOf(last);
  const to = order.indexOf(key);
  const range = shift && from >= 0 && to >= 0 ? order.slice(Math.min(from, to), Math.max(from, to) + 1) : [key];
  for (const k of range) if (on) next.add(k); else next.delete(k);
  return next;
}

/** The header tick box: ticks every row of the page, or unticks them when all already are. */
export function pickPage<K>(picked: Set<K>, page: K[]): Set<K> {
  const all = page.length > 0 && page.every((k) => picked.has(k));
  return all ? new Set([...picked].filter((k) => !page.includes(k))) : new Set([...picked, ...page]);
}
