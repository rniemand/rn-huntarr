import { defineConfig, type Plugin } from 'vite';
import { svelte } from '@sveltejs/vite-plugin-svelte';

/** PLAY-42: what a device keeps to open the app without the server. hls.js only plays video, which needs it. */
const offline = (): Plugin => ({
  name: 'offline',
  apply: 'build',
  generateBundle(_, bundle) {
    const files = ['/', '/theme.js', '/favicon.svg', '/icon-192.png', ...Object.keys(bundle).filter((f) => f.startsWith('assets/') && !/^assets\/hls-/.test(f)).map((f) => `/${f}`)];
    this.emitFile({ type: 'asset', fileName: 'offline.json', source: JSON.stringify({ files }) });
  },
});

// Built into the host's wwwroot; in dev, /api and /ping go to the .NET app on 9705.
export default defineConfig({
  plugins: [svelte(), offline()],
  build: { outDir: '../src/RnHuntarr/wwwroot', emptyOutDir: true },
  server: {
    port: 5173,
    proxy: { '/api': 'http://localhost:9705', '/ping': 'http://localhost:9705' },
  },
});
