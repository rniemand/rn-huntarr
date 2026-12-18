// UI-22: short app-wide messages ("Added to …", "Couldn't …") in one corner, instead of each page's own note line.
/** UI-23: a button on the toast (Undo), which runs once and closes it. */
export interface ToastAction { label: string; run: () => unknown }
export interface Toast { id: number; text: string; ok: boolean; action?: ToastAction }

export const toasts = $state<Toast[]>([]);
let counter = 0;
const timers = new Map<number, ReturnType<typeof setTimeout>>();
let held = false;

export function dismiss(id: number) {
  const i = toasts.findIndex((t) => t.id === id);
  if (i >= 0) toasts.splice(i, 1);
  clearTimeout(timers.get(id));
  timers.delete(id);
  if (held) release(); // the toast under the pointer or focus may be the one that went, so no leave event would come
}

function start({ id, ok, action }: Toast) {
  clearTimeout(timers.get(id));
  timers.set(id, setTimeout(() => dismiss(id), ok && !action ? 4000 : 8000));
}

/** UI-47: while the pointer or the focus is on the toasts they stay; afterwards each gets its full time again. */
export function hold() {
  held = true;
  for (const timer of timers.values()) clearTimeout(timer);
}
export function release() {
  if (!held) return;
  held = false;
  toasts.forEach(start);
}

/** Shows a message for a few seconds (errors and ones with an action longer); at most four at once, the oldest go first. */
export function toast(text: string, ok = true, action?: ToastAction) {
  const added: Toast = { id: counter++, text, ok, action };
  toasts.push(added);
  if (toasts.length > 4) dismiss(toasts[0].id);
  if (!held) start(added);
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
