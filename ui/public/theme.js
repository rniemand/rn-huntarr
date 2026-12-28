// UI-53: the theme, set before the first paint (the app's scripts come later, and the CSP allows no inline script).
// Same key and rules as src/lib/theme.svelte.ts.
(() => {
  let mode = null;
  let text = '';
  try { mode = localStorage.getItem('rn-huntarr.theme'); text = localStorage.getItem('rn-huntarr.text-size') ?? ''; } catch { /* storage blocked: follow the device */ }
  const light = mode === 'light' || (mode !== 'dark' && matchMedia('(prefers-color-scheme: light)').matches);
  document.documentElement.dataset.theme = light ? 'light' : 'dark';
  document.documentElement.dataset.text = text; // UI-84: as src/lib/textSize.ts
  if (light) document.querySelector('meta[name="theme-color"]')?.setAttribute('content', '#ffffff');
})();
