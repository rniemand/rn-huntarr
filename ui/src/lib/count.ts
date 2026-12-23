const format = new Intl.NumberFormat('en-US');

/** UI-64: a count as "1,000" whatever the browser's language, "—" when unknown. For titles, labels and toasts; markup uses Count.svelte. */
export const formatCount = (n: number | null | undefined) => (n == null ? '—' : format.format(n));
