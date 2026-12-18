// UI-27: a page's filters live in the address (`?q=…`), as its tabs do (UI-26), so a reload or a shared link shows the same view.

/** The filter's value from the address, or null. */
export const urlParam = (name: string) => new URLSearchParams(location.search).get(name);

/** Writes the filter into the address, replacing the history entry; empty (or the default, passed as null) removes it. */
export function setUrlParam(name: string, value: string | number | null | undefined) {
  const url = new URL(location.href);
  const text = value == null ? '' : String(value);
  if ((url.searchParams.get(name) ?? '') === text) return;
  if (text) url.searchParams.set(name, text);
  else url.searchParams.delete(name);
  history.replaceState(history.state, '', url);
}
