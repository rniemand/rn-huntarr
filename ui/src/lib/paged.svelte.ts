// QUEUE-17: the pages of a My Songs list. The page size is kept in this browser, one for all of them.
const sizeKey = 'rn-huntarr.playlist.page-size';
export const pageSizes = [25, 50, 100];

/** `list` is everything to page through; back to page 1 when what `reset` reads (the search, a filter) changes. */
export class Paged<T> {
  page = $state(1);
  size = $state(pageSizes.find((n) => n === Number(localStorage.getItem(sizeKey))) ?? 25);
  private at = $derived.by(() => Math.min(this.page, this.pages)); // the list may have shrunk under the page
  rows = $derived.by(() => this.list().slice((this.at - 1) * this.size, this.at * this.size));

  constructor(private list: () => T[], reset: () => unknown) {
    $effect(() => {
      reset();
      this.page = 1;
    });
  }

  get total() { return this.list().length; }
  get pages() { return Math.max(1, Math.ceil(this.total / this.size)); }
  resize(size: number) {
    [this.size, this.page] = [size, 1];
    localStorage.setItem(sizeKey, String(size));
  }
}
