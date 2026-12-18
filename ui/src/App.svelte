<script lang="ts">
  import { setUnauthorizedHandler, message } from './lib/api';
  import { route, navigate, interceptLinks, leaving, pageKey } from './lib/router.svelte';
  import Modal from './components/Modal.svelte';
  import { session, refreshSession, returnKey } from './lib/session.svelte';
  import Layout from './Layout.svelte';
  import { pullPrefs, prefsPulled, forgetPrefs } from './lib/prefs';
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
  import MySongs from './pages/MySongs.svelte';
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
  import { player, current } from './lib/player.svelte';

  let loadError = $state('');

  setUnauthorizedHandler(() => {
    session.authenticated = false;
    refreshSession().catch(() => {});
  });

  refreshSession().catch((e) => (loadError = message(e)));
  // UI-24: signed in on this page (not when it loaded): bring in the user's prefs, reloading if they differ from this browser's.
  $effect(() => {
    if (!session.ready) return;
    if (!session.authenticated) forgetPrefs();
    else if (!prefsPulled()) pullPrefs().then((changed) => changed && location.reload(), () => {});
  });

  // Where the current session may be: setup until an account exists, login until signed in (AUTH-02, AUTH-03).
  $effect(() => {
    if (!session.ready) return;
    const path = route.path;
    if (session.setupRequired) {
      if (path !== '/setup') navigate('/setup', true, true);
    } else if (!session.authenticated) {
      if (path !== '/login') {
        sessionStorage.setItem(returnKey, location.pathname + location.search + location.hash);
        navigate('/login', true, true);
      }
    } else if (path === '/login' || (path === '/setup' && !session.wizard)) {
      const back = sessionStorage.getItem(returnKey) ?? '/';
      sessionStorage.removeItem(returnKey);
      navigate(back, true, true);
    }
  });

  // UI-30: the browser tab is named after the page's heading, led by the song while one plays.
  let heading = $state('');
  $effect(() => {
    const read = () => (heading = document.querySelector('main h1, h1')?.textContent?.replace(/\s+/g, ' ').trim() ?? '');
    const watch = new MutationObserver(read);
    watch.observe(document.body, { subtree: true, childList: true, characterData: true });
    read();
    return () => watch.disconnect();
  });
  $effect(() => {
    const song = current();
    document.title = [song && !player.paused ? `▶ ${song.title}` : '', heading, 'RnHuntarr'].filter(Boolean).join(' · ');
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
    {#key pageKey.n}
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
    {:else if route.path === '/liked' || route.path === '/rated' || route.path === '/recent' || route.path === '/disliked' || /^\/queues(\/\d+)?$/.test(route.path)}
      <MySongs path={route.path} />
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
    {/key}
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
