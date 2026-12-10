// UI-13: light or dark theme, kept in this browser; dark unless the user picked light.
const key = 'rn-huntarr.theme';

export const theme = $state({ light: localStorage.getItem(key) === 'light' });

$effect.root(() => {
  $effect(() => {
    document.documentElement.dataset.theme = theme.light ? 'light' : 'dark';
    localStorage.setItem(key, theme.light ? 'light' : 'dark');
  });
});

export function toggleTheme() {
  theme.light = !theme.light;
}
