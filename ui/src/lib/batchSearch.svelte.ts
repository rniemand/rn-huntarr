import { message } from './api';
import { toast } from './toast.svelte';
import { formatCount } from './count';
import type { SearchAnswer } from './history';

/** MISS-04, LIB-63, CLEAN-04: searches (or, as `did` says, deletes) ticked rows one after another. What fails is counted, and named in the closing toast, as are
 * the downloads found when every `search` returned the answer that says so (LIB-88). */
export class BatchSearch {
  progress = $state<{ at: number; of: number } | null>(null);
  #stopped = false;
  /** The search under way finishes; no more start. */
  stop = () => { this.#stopped = true; };

  async run<T>(rows: T[], search: (row: T) => Promise<unknown>, count: (n: number) => string, did = 'searched', undo?: (rows: T[]) => unknown) {
    let [done, failed, reason] = [0, 0, ''];
    const found: (number | undefined)[] = [];
    const ok: T[] = [];
    this.#stopped = false;
    for (const row of rows) {
      if (this.#stopped) break;
      this.progress = { at: ++done, of: rows.length };
      try {
        found.push(((await search(row)) as SearchAnswer)?.grabbed);
        ok.push(row);
      } catch (e) {
        failed++;
        reason = message(e);
      }
    }
    this.progress = null;
    const n = found.length && found.every((x) => x !== undefined) ? found.reduce((a, b) => a! + b!, 0)! : null;
    const all = `${formatCount(done - failed)} of ${count(rows.length)} ${did}${n === null ? '' : `, ${n ? formatCount(n) : 'no'} download${n === 1 ? '' : 's'} found`}`;
    toast(failed ? `${all}; ${formatCount(failed)} failed: ${reason}` : `${all}.`, !failed,
      undo && ok.length ? { label: 'Undo', run: () => undo(ok) } : undefined);
  }
}
