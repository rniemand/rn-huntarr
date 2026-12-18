// UI-22: short app-wide messages ("Added to …", "Couldn't …") in one corner, instead of each page's own note line.
export interface Toast { id: number; text: string; ok: boolean }

export const toasts = $state<Toast[]>([]);
let counter = 0;

export function dismiss(id: number) {
  const i = toasts.findIndex((t) => t.id === id);
  if (i >= 0) toasts.splice(i, 1);
}

/** Shows a message for a few seconds (errors longer); at most four at once, the oldest go first. */
export function toast(text: string, ok = true) {
  const id = counter++;
  toasts.push({ id, text, ok });
  if (toasts.length > 4) toasts.shift();
  setTimeout(() => dismiss(id), ok ? 4000 : 8000);
}
