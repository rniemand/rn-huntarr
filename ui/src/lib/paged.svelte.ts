// QUEUE-17: the pages of a My Songs list. The page size is kept in this browser, one for all of them.
const sizeKey = 'rn-huntarr.playlist.page-size';
export const pageSizes = [25, 50, 100];

// QUEUE-19, UI-71: each list's search and page, kept while the app is open, so coming back from an album finds the list as it was.
const views: Record<string, { query: string; page: number; kind?: string; month?: string }> = {};
export const listView = (list: string) => (views[list] ??= { query: '', page: 1 });

/** `list` is everything to page through; back to page 1 when what `reset` reads (the search, a filter) changes. `kept` holds the page. */
export class Paged<T> {
  page = $state(1);
  size = $state(pageSizes.find((n) => n === Number(localStorage.getItem(sizeKey))) ?? 25);
  private at = $derived.by(() => Math.min(this.page, this.pages)); // the list may have shrunk under the page
  rows = $derived.by(() => this.list().slice((this.at - 1) * this.size, this.at * this.size));

  constructor(private list: () => T[], reset: () => unknown, kept: { page: number }) {
    this.page = kept.page;
    let opening = true;
    $effect(() => {
      reset();
      if (!opening) this.page = 1;
      opening = false;
    });
    $effect(() => void (kept.page = this.page));
  }

  get total() { return this.list().length; }
  get pages() { return Math.max(1, Math.ceil(this.total / this.size)); }
  resize(size: number) {
    [this.size, this.page] = [size, 1];
    localStorage.setItem(sizeKey, String(size));
  }
}
