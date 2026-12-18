// UI-13: the theme, kept in this browser. UI-37: System (the default) follows the device's dark mode; Dark and Light are fixed.
const key = 'rn-huntarr.theme';
export type ThemeMode = 'system' | 'dark' | 'light';
const modes: ThemeMode[] = ['system', 'light', 'dark'];
const stored = localStorage.getItem(key);
const prefersDark = matchMedia('(prefers-color-scheme: dark)');

class Theme {
  mode = $state<ThemeMode>(modes.find((m) => m === stored) ?? 'system');
  systemLight = $state(!prefersDark.matches);
  light = $derived(this.mode === 'system' ? this.systemLight : this.mode === 'light');
}
export const theme = new Theme();
prefersDark.addEventListener('change', (e) => (theme.systemLight = !e.matches));

$effect.root(() => {
  $effect(() => {
    document.documentElement.dataset.theme = theme.light ? 'light' : 'dark';
    localStorage.setItem(key, theme.mode);
    document.querySelector('meta[name="theme-color"]')?.setAttribute('content', theme.light ? '#ffffff' : '#1a1f25'); // the --panel colours
  });
});

/** System, then Light, then Dark. */
export function toggleTheme() {
  theme.mode = modes[(modes.indexOf(theme.mode) + 1) % modes.length];
}
