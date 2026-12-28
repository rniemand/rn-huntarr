// UI-22: short app-wide messages ("Added to …", "Couldn't …") in one corner, instead of each page's own note line.
/** UI-23: a button on the toast (Undo), which runs once and closes it. */
export interface ToastAction { label: string; run: () => unknown }
export interface Toast { id: number; text: string; ok: boolean; action?: ToastAction; seconds?: number }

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

function start({ id, ok, action, seconds }: Toast) {
  clearTimeout(timers.get(id));
  timers.set(id, setTimeout(() => dismiss(id), seconds ? seconds * 1000 : ok && !action ? 4000 : 8000));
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

/** Shows a message for a few seconds (errors and ones with an action longer), or as many as said; at most four at once, the oldest go first. */
export function toast(text: string, ok = true, action?: ToastAction, seconds?: number) {
  const added: Toast = { id: counter++, text, ok, action, seconds };
  toasts.push(added);
  if (toasts.length > 4) dismiss(toasts[0].id);
  if (!held) start(added);
  return added.id;
}

/** UI-76: over plain http there is no navigator.clipboard; a selected text field can still be copied from. */
function copySelected(text: string): boolean {
  const focused = document.activeElement;
  const field = Object.assign(document.createElement('textarea'), { value: text, readOnly: true });
  field.style.cssText = 'position: fixed; top: 0; opacity: 0';
  (focused?.closest('dialog') ?? document.body).append(field); // outside an open dialog nothing can be selected
  field.select();
  try {
    return document.execCommand('copy');
  } finally {
    field.remove();
    if (focused instanceof HTMLElement) focused.focus({ preventScroll: true });
  }
}

/** Copies text to the clipboard and says so (or that the browser refused). True: it was copied. */
export async function copyText(text: string, done: string): Promise<boolean> {
  const copied = await (navigator.clipboard ? navigator.clipboard.writeText(text).then(() => true, () => false) : copySelected(text));
  toast(copied ? done : "Couldn't copy: the browser refused.", copied);
  return copied;
}
