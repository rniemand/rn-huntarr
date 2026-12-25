import { mount } from 'svelte';
import './app.css';
import './lib/install.svelte'; // UI-83: the browser says early that it can install the app
import { hideBroken } from './lib/images';
import { pullPrefs } from './lib/prefs';

hideBroken(document);

// UI-24: the user's saved prefs are in localStorage before any module reads them, so the app is loaded after the pull.
pullPrefs()
  .catch(() => false)
  .finally(async () => {
    await import('./lib/theme.svelte');
    const { default: App } = await import('./App.svelte');
    const target = document.getElementById('app')!;
    target.replaceChildren(); // the loading message
    mount(App, { target });
  });
