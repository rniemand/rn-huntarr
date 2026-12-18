import { mount } from 'svelte';
import './app.css';
import { pullPrefs } from './lib/prefs';

// UI-24: the user's saved prefs are in localStorage before any module reads them, so the app is loaded after the pull.
pullPrefs()
  .catch(() => false)
  .finally(async () => {
    await import('./lib/theme.svelte');
    const { default: App } = await import('./App.svelte');
    mount(App, { target: document.getElementById('app')! });
  });
