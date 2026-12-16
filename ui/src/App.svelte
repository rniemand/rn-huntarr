<script lang="ts">
  import { setUnauthorizedHandler, message } from './lib/api';
  import { route, navigate, interceptLinks, leaving } from './lib/router.svelte';
  import Modal from './components/Modal.svelte';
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
  import Profilarr from './pages/Profilarr.svelte';
  import Prowlarr from './pages/Prowlarr.svelte';
  import LikedSongs from './pages/LikedSongs.svelte';
  import SavedQueues from './pages/SavedQueues.svelte';
  import SavedQueue from './pages/SavedQueue.svelte';
  import Encoder from './pages/Encoder.svelte';
  import Performance from './pages/Performance.svelte';
  import SonarrShows from './pages/library/SonarrShows.svelte';
  import SonarrShow from './pages/library/SonarrShow.svelte';
  import SonarrSeason from './pages/library/SonarrSeason.svelte';
  import SonarrCalendar from './pages/library/SonarrCalendar.svelte';
  import RadarrCalendar from './pages/library/RadarrCalendar.svelte';
  import LidarrCalendar from './pages/library/LidarrCalendar.svelte';
  import RadarrMovies from './pages/library/RadarrMovies.svelte';
  import RadarrMovie from './pages/library/RadarrMovie.svelte';
  import LidarrArtists from './pages/library/LidarrArtists.svelte';
  import LidarrArtist from './pages/library/LidarrArtist.svelte';
  import LidarrAlbum from './pages/library/LidarrAlbum.svelte';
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

  function leave(e: SubmitEvent) {
    e.preventDefault();
    const go = leaving.go;
    leaving.go = null;
    go?.();
  }

  const apps: Record<string, string> = { sonarr: 'Sonarr', radarr: 'Radarr', lidarr: 'Lidarr' };
  const pages: Record<string, string> = {
  };
  const appMatch = $derived(route.path.match(/^\/apps\/([a-z]+)$/));
  const savedQueueMatch = $derived(route.path.match(/^\/queues\/(\d+)$/)); // QUEUE-01
  const calendarMatch = $derived(route.path.match(/^\/(sonarr|radarr|lidarr)\/([0-9a-f-]{36})\/calendar$/)); // LIB-22, LIB-23, LIB-24
  const libraryMatch = $derived(route.path.match(/^\/(sonarr|radarr|lidarr)\/([0-9a-f-]{36})(?:\/(\d+))?(?:\/(\d+))?$/)); // LIB-02, LIB-04, LIB-06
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
    {:else if route.path === '/apps/profilarr'}
      <Profilarr />
    {:else if route.path === '/apps/prowlarr'}
      <Prowlarr />
    {:else if appMatch && apps[appMatch[1]]}
      {#key appMatch[1]}
        <AppPage app={appMatch[1] as AppName} />
      {/key}
    {:else if calendarMatch}
      {#key route.path}
        {#if calendarMatch[1] === 'sonarr'}<SonarrCalendar id={calendarMatch[2]} />{:else if calendarMatch[1] === 'radarr'}<RadarrCalendar id={calendarMatch[2]} />{:else}<LidarrCalendar id={calendarMatch[2]} />{/if}
      {/key}
    {:else if libraryMatch}
      {@const [, app, id, a, b] = libraryMatch}
      {#key route.path}
        {#if app === 'sonarr'}
          {#if b}<SonarrSeason {id} seriesId={a} season={b} />{:else if a}<SonarrShow {id} seriesId={a} />{:else}<SonarrShows {id} />{/if}
        {:else if app === 'radarr' && !b}
          {#if a}<RadarrMovie {id} movieId={a} />{:else}<RadarrMovies {id} />{/if}
        {:else if app === 'lidarr'}
          {#if b}<LidarrAlbum {id} artistId={a} albumId={b} />{:else if a}<LidarrArtist {id} artistId={a} />{:else}<LidarrArtists {id} />{/if}
        {:else}
          <Placeholder title="Not found" missing />
        {/if}
      {/key}
    {:else if route.path === '/user' && session.mode === 'login'}
      <User />
    {:else if route.path === '/liked'}
      <LikedSongs />
    {:else if route.path === '/queues'}
      <SavedQueues />
    {:else if savedQueueMatch}
      {#key route.path}<SavedQueue id={savedQueueMatch[1]} />{/key}
    {:else if route.path === '/encoder'}
      <Encoder />
    {:else if route.path === '/performance'}
      <Performance />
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

<Modal bind:open={() => leaving.go !== null, (v) => { if (!v) leaving.go = null; }} title="Unsaved changes">
  <form onsubmit={leave}>
    <p>You have unsaved changes. Leave this page and discard them?</p>
    <div class="actions">
      <button type="button" onclick={() => (leaving.go = null)}>Cancel</button>
      <button class="danger">Leave</button>
    </div>
  </form>
</Modal>
