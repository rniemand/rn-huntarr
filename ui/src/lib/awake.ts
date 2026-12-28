/** Keeps the screen on until the returned function is called. The browser lets go whenever the page is hidden, so it is asked again after that. Only over https. */
export function keepAwake(): () => void {
  let on = true;
  let lock: WakeLockSentinel | null = null;
  const release = (l: WakeLockSentinel | null) => void l?.release().catch(() => {});
  async function ask() {
    if (document.hidden) return;
    const got = await navigator.wakeLock?.request('screen').catch(() => null) ?? null;
    if (on) lock = got;
    else release(got);
  }
  void ask();
  document.addEventListener('visibilitychange', ask);
  return () => {
    on = false;
    document.removeEventListener('visibilitychange', ask);
    release(lock);
  };
}
