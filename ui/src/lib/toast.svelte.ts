// UI-22: short app-wide messages ("Added to …", "Couldn't …") in one corner, instead of each page's own note line.
/** UI-23: a button on the toast (Undo), which runs once and closes it. */
export interface ToastAction { label: string; run: () => unknown }
export interface Toast { id: number; text: string; ok: boolean; action?: ToastAction }

export const toasts = $state<Toast[]>([]);
let counter = 0;

export function dismiss(id: number) {
  const i = toasts.findIndex((t) => t.id === id);
  if (i >= 0) toasts.splice(i, 1);
}

/** Shows a message for a few seconds (errors and ones with an action longer); at most four at once, the oldest go first. */
export function toast(text: string, ok = true, action?: ToastAction) {
  const id = counter++;
  toasts.push({ id, text, ok, action });
  if (toasts.length > 4) toasts.shift();
  setTimeout(() => dismiss(id), ok && !action ? 4000 : 8000);
}

/** Copies text to the clipboard and says so (or that the browser refused). */
export async function copyText(text: string, done: string) {
  try {
    await navigator.clipboard.writeText(text);
    toast(done);
  } catch {
    toast("Couldn't copy: the browser refused.", false);
  }
}
