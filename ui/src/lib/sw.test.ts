import { expect, test } from 'vitest';
import script from '../../public/sw.js?raw';

// REQ-15: runs the service worker's script with stand-ins for what the browser gives it.
async function tap(...answers: boolean[]) {
  const did: string[] = [];
  const on: Record<string, (e: unknown) => void> = {};
  const tabs = answers.map((yes, i) => ({
    focus: async () => void did.push(`focus ${i}`),
    postMessage: (m: { free?: boolean; open?: string }, ports?: MessagePort[]) => { if (m.open) did.push(`open ${m.open} in ${i}`); else if (yes) ports![0].postMessage(true); },
  }));
  const clients = { matchAll: async () => tabs, openWindow: async (url: string) => void did.push(`new ${url}`) };
  new Function('addEventListener', 'clients', script)((name: string, run: (e: unknown) => void) => (on[name] = run), clients);
  let done: Promise<unknown> | undefined;
  on.notificationclick({ notification: { close() {}, data: '/media/problems' }, waitUntil: (p: Promise<unknown>) => (done = p) });
  await done;
  return did;
}

test('a tapped message opens in a free window, else in a new one (REQ-15)', async () => {
  expect(await tap(false, true)).toEqual(['focus 1', 'open /media/problems in 1']);
  expect(await tap(false)).toEqual(['new /media/problems']);
  expect(await tap()).toEqual(['new /media/problems']);
});
