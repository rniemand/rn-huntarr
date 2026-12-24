/** QUEUE-19: a free name for a playlist's copy: names are unique whatever their case, and at most 100 characters. */
export function copyName(name: string, taken: string[]): string {
  const used = new Set(taken.map((t) => t.toLowerCase()));
  for (let n = 1; ; n++) {
    const end = n === 1 ? ' (copy)' : ` (copy ${n})`;
    const free = name.slice(0, 100 - end.length).trimEnd() + end;
    if (!used.has(free.toLowerCase())) return free;
  }
}
