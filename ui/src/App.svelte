<script lang="ts">
  import { setUnauthorizedHandler, message } from './lib/api';
  import { route, navigate, interceptLinks } from './lib/router.svelte';
  import { session, refreshSession } from './lib/session.svelte';
  import Layout from './Layout.svelte';
  import Login from './pages/Login.svelte';
  import Setup from './pages/Setup.svelte';
  import Home from './pages/Home.svelte';
  import Placeholder from './pages/Placeholder.svelte';
  import AppPage from './pages/AppPage.svelte';
  import Logs from './pages/Logs.svelte';
  import History from './pages/History.svelte';
  import Settings from './pages/Settings.svelte';
  import User from './pages/User.svelte';
  import Scheduling from './pages/Scheduling.svelte';
  import Sabnzbd from './pages/Sabnzbd.svelte';
  import SonarrLibrary from './pages/SonarrLibrary.svelte';
  import RadarrLibrary from './pages/RadarrLibrary.svelte';
  import LidarrLibrary from './pages/LidarrLibrary.svelte';
  import type { AppName } from './lib/settings';

  let loadError = $state('');

  setUnauthorizedHandler(() => {
    session.authenticated = false;
    refreshSession().catch(() => {});
  });

  refreshSession().catch((e) => (loadError = message(e)));

  // Where the current session may be: setup until an account exists, login until signed in (AUTH-02, AUTH-03).
  $effect(() => {
    if (!session.ready) return;
    const path = route.path;
    if (session.setupRequired) {
      if (path !== '/setup') navigate('/setup', true, true);
    } else if (!session.authenticated) {
      if (path !== '/login') navigate('/login', true, true);
    } else if (path === '/login' || (path === '/setup' && !session.wizard)) {
      navigate('/', true, true);
    }
  });

  const apps: Record<string, string> = { sonarr: 'Sonarr', radarr: 'Radarr', lidarr: 'Lidarr' };
  const pages: Record<string, string> = {
  };
  const appMatch = $derived(route.path.match(/^\/apps\/([a-z]+)$/));
  const libraryMatch = $derived(route.path.match(/^\/(sonarr|radarr|lidarr)\/([0-9a-f-]{36})$/)); // LIB-02, LIB-04, LIB-06
</script>

<svelte:window onclick={interceptLinks} />

{#if loadError}
  <main class="center"><p class="error">Can't reach RnHuntarr: {loadError}</p></main>
{:else if !session.ready}
  <main class="center"><p class="muted">Loading…</p></main>
{:else if route.path === '/setup'}
  <Setup />
{:else if route.path === '/login'}
  <Login />
{:else if session.authenticated}
  <Layout>
    {#if route.path === '/'}
      <Home />
    {:else if route.path === '/apps/sabnzbd'}
      <Sabnzbd />
    {:else if appMatch && apps[appMatch[1]]}
      {#key appMatch[1]}
        <AppPage app={appMatch[1] as AppName} />
      {/key}
    {:else if libraryMatch}
      {#key libraryMatch[2]}
        {#if libraryMatch[1] === 'sonarr'}<SonarrLibrary id={libraryMatch[2]} />{:else if libraryMatch[1] === 'radarr'}<RadarrLibrary id={libraryMatch[2]} />{:else}<LidarrLibrary id={libraryMatch[2]} />{/if}
      {/key}
    {:else if route.path === '/user' && session.mode === 'login'}
      <User />
    {:else if route.path === '/scheduling'}
      <Scheduling />
    {:else if route.path === '/settings'}
      <Settings />
    {:else if route.path === '/history'}
      <History />
    {:else if route.path === '/logs'}
      <Logs />
    {:else if pages[route.path]}
      <Placeholder title={pages[route.path]} />
    {:else}
      <Placeholder title="Not found" missing />
    {/if}
  </Layout>
{/if}
