import { message } from './api';
import { toast } from './toast.svelte';
import { formatCount } from './count';

/** MISS-04, LIB-63, CLEAN-04: searches (or, as `did` says, deletes) ticked rows one after another. What fails is counted, and named in the closing toast. */
export class BatchSearch {
  progress = $state<{ at: number; of: number } | null>(null);
  #stopped = false;
  /** The search under way finishes; no more start. */
  stop = () => { this.#stopped = true; };

  async run<T>(rows: T[], search: (row: T) => Promise<unknown>, count: (n: number) => string, did = 'searched') {
    let [done, failed, reason] = [0, 0, ''];
    this.#stopped = false;
    for (const row of rows) {
      if (this.#stopped) break;
      this.progress = { at: ++done, of: rows.length };
      try {
        await search(row);
      } catch (e) {
        failed++;
        reason = message(e);
      }
    }
    this.progress = null;
    const all = `${formatCount(done - failed)} of ${count(rows.length)} ${did}`;
    toast(failed ? `${all}; ${formatCount(failed)} failed: ${reason}` : `${all}.`, !failed);
  }
}
