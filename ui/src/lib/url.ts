// The address's `?name=value` parts: which view is open (UI-26, HOME-08). Filters stay out of it (UI-27).

/** The value from the address, or null. */
export const urlParam = (name: string) => new URLSearchParams(location.search).get(name);

/** Writes the value into the address, replacing the history entry; empty (or the default, passed as null) removes it. */
export function setUrlParam(name: string, value: string | number | null | undefined) {
  const url = new URL(location.href);
  const text = value == null ? '' : String(value);
  if ((url.searchParams.get(name) ?? '') === text) return;
  if (text) url.searchParams.set(name, text);
  else url.searchParams.delete(name);
  history.replaceState(history.state, '', url);
}
