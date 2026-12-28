// The address's `?name=value` parts: which view is open (UI-26, HOME-08). Filters stay out of it (UI-27).

/** The value from the address, or null. */
export const urlParam = (name: string) => new URLSearchParams(location.search).get(name);

/** UI-52: where an admin finds something new by name and adds it: the app's Search tab on Home, with the words filled in. */
export const lookupPath = (app: string, term: string) => `/?app=${app}&${app}=search&${app}-find=${encodeURIComponent(term.slice(0, 200))}`;

/** Writes the value into the address, replacing the history entry; empty (or the default, passed as null) removes it. */
export function setUrlParam(name: string, value: string | number | null | undefined) {
  const url = new URL(location.href);
  const text = value == null ? '' : String(value);
  if ((url.searchParams.get(name) ?? '') === text) return;
  if (text) url.searchParams.set(name, text);
  else url.searchParams.delete(name);
  history.replaceState(history.state, '', url);
}
