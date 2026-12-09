import { defineConfig } from 'vite';
import { svelte } from '@sveltejs/vite-plugin-svelte';

// Built into the host's wwwroot; in dev, /api and /ping go to the .NET app on 9705.
export default defineConfig({
  plugins: [svelte()],
  build: { outDir: '../src/RnHuntarr/wwwroot', emptyOutDir: true },
  server: {
    port: 5173,
    proxy: { '/api': 'http://localhost:9705', '/ping': 'http://localhost:9705' },
  },
});
