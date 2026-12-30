<script lang="ts">
  import { untrack, type Component } from 'svelte';
  import { setUnauthorizedHandler, message } from './lib/api';
  import { route, navigate, openView, interceptLinks, leaving, pageKey } from './lib/router.svelte';
  import Modal from './components/Modal.svelte';
  import { session, refreshSession, startAfresh, returnKey } from './lib/session.svelte';
  import Layout from './Layout.svelte';
  import { pullPrefs, prefsPulled, forgetPrefs } from './lib/prefs';
  import { catchUp, keepApp, rememberUser, savedSongs } from './lib/offline.svelte';
  import { savedVideos, tellPlaces } from './lib/savedVideos.svelte';
  import { catchUpShows } from './lib/keepAhead.svelte'; // MEDIA-76
  import { tellLatePlaces } from './lib/latePlaces';
  import { catchUpPlays } from './lib/plays.svelte';
  import { watchCasts } from './lib/cast.svelte';
  import { connection } from './lib/connection.svelte';
  import Remote from './components/Remote.svelte';
  import Login from './pages/Login.svelte';
  import NewPassword from './pages/NewPassword.svelte';
  import Placeholder from './pages/Placeholder.svelte';
  import type { AppName } from './lib/settings';
  import { userPath, mediaHome } from './lib/userPaths';
  import { loadSources, sources } from './lib/titles.svelte';
  import { player, current } from './lib/player.svelte';

  // UI-54: each page is a file of its own, so the first one opens without waiting for the rest. The others follow once the
  // browser is idle: pages then open at once, also after an update has replaced the files on the server.
  const lazy = {
    Setup: () => import('./pages/Setup.svelte'),
    ChoosePassword: () => import('./pages/ChoosePassword.svelte'), // AUTH-13
    Invite: () => import('./pages/Invite.svelte'), // USERS-39
    Home: () => import('./pages/Home.svelte'),
    AppPage: () => import('./pages/AppPage.svelte'),
    Logs: () => import('./pages/Logs.svelte'),
    Settings: () => import('./pages/Settings.svelte'),
    Watch: () => import('./pages/Watch.svelte'),
    User: () => import('./pages/User.svelte'),
    Users: () => import('./pages/Users.svelte'),
    LetTvIn: () => import('./pages/LetTvIn.svelte'), // AUTH-12
    Scheduling: () => import('./pages/Scheduling.svelte'),
    Sabnzbd: () => import('./pages/Sabnzbd.svelte'),
    Profilarr: () => import('./pages/Profilarr.svelte'),
    Prowlarr: () => import('./pages/Prowlarr.svelte'),
    Plex: () => import('./pages/Plex.svelte'),
    MySongs: () => import('./pages/MySongs.svelte'),
    MediaMovie: () => import('./pages/media/MediaMovie.svelte'),
    MediaShow: () => import('./pages/media/MediaShow.svelte'),
    MediaHome: () => import('./pages/media/MediaHome.svelte'),
    MediaGrid: () => import('./pages/media/MediaGrid.svelte'),
    MediaMusic: () => import('./pages/media/MediaMusic.svelte'),
    MediaArtist: () => import('./pages/media/MediaArtist.svelte'),
    MediaHistory: () => import('./pages/media/MediaHistory.svelte'),
    MediaAlbums: () => import('./pages/media/MediaAlbums.svelte'),
    MediaListenedDays: () => import('./pages/media/MediaListenedDays.svelte'), // PLAY-53
    MediaListening: () => import('./pages/media/MediaListening.svelte'),
    MediaViewing: () => import('./pages/media/MediaViewing.svelte'),
    Offline: () => import('./pages/Offline.svelte'), // PLAY-42
    MediaMessages: () => import('./pages/media/MediaMessages.svelte'), // NOTIFY-23
    MediaDownloads: () => import('./pages/media/MediaDownloads.svelte'), // MEDIA-74
    MediaPick: () => import('./pages/media/MediaPick.svelte'), // MEDIA-77
    Guest: () => import('./pages/Guest.svelte'), // PLAY-51
    MediaWakeUps: () => import('./pages/media/MediaWakeUps.svelte'), // CAST-17
    MediaNights: () => import('./pages/media/MediaNights.svelte'), // MEDIA-99
    MediaMoments: () => import('./pages/media/MediaMoments.svelte'), // WATCH-65
    MediaYear: () => import('./pages/media/MediaYear.svelte'), // WATCH-65
    MediaListen: () => import('./pages/media/MediaListen.svelte'), // PLAY-47
    MediaThumbs: () => import('./pages/media/MediaThumbs.svelte'),
    MediaFollowing: () => import('./pages/media/MediaFollowing.svelte'),
    MediaCalendar: () => import('./pages/media/MediaCalendar.svelte'),
    MediaPerson: () => import('./pages/media/MediaPerson.svelte'),
    MediaProblems: () => import('./pages/media/MediaProblems.svelte'),
    MediaCollections: () => import('./pages/media/MediaCollections.svelte'),
    MediaRequests: () => import('./pages/media/MediaRequests.svelte'),
    MediaAlbum: () => import('./pages/media/MediaAlbum.svelte'),
    Cleanup: () => import('./pages/Cleanup.svelte'),
    Jobs: () => import('./pages/Jobs.svelte'),
    Performance: () => import('./pages/Performance.svelte'),
    SonarrShows: () => import('./pages/library/SonarrShows.svelte'),
    SonarrShow: () => import('./pages/library/SonarrShow.svelte'),
    SonarrSeason: () => import('./pages/library/SonarrSeason.svelte'),
    Calendar: () => import('./pages/Calendar.svelte'),
    RadarrMovies: () => import('./pages/library/RadarrMovies.svelte'),
    RadarrMovie: () => import('./pages/library/RadarrMovie.svelte'),
    LidarrArtists: () => import('./pages/library/LidarrArtists.svelte'),
    LidarrArtist: () => import('./pages/library/LidarrArtist.svelte'),
    LidarrAlbum: () => import('./pages/library/LidarrAlbum.svelte'),
  };
  type Lazy = () => Promise<{ default: Component<any> }>;
  const idle = window.requestIdleCallback ?? ((run: () => void) => setTimeout(run, 2000)); // Safari has none
  setTimeout(() => idle(() => Object.values(lazy).forEach((load) => load().catch(() => {}))), 3000);

  let loadError = $state('');

  setUnauthorizedHandler(() => {
    const was = session.authenticated;
    session.authenticated = false;
    refreshSession().then(() => { if (was && !session.authenticated) startAfresh(); }, () => {}); // USERS-24
  });

  refreshSession().then(() => { rememberUser(session.username); if (session.username) keepApp().catch(() => {}); }).catch((e) => (loadError = message(e))); // PLAY-42
  // PLAY-44: what was missed while RnHuntarr was out of reach, or this app closed
  $effect(() => {
    if (!session.ready || !session.authenticated || !session.username || session.mustChangePassword || connection.lost) return;
    const run = () => { if (!document.hidden) void tellPlaces().then(() => tellLatePlaces(session.username ?? '')).then(catchUpPlays).then(() => Promise.all([catchUp(), catchUpShows()])).catch(() => {}); };
    const t = setTimeout(run, 5000); // the page first
    document.addEventListener('visibilitychange', run);
    return () => { clearTimeout(t); document.removeEventListener('visibilitychange', run); };
  });
  // CAST-06
  $effect(() => {
    if (session.ready && session.authenticated && !session.mustChangePassword) return untrack(watchCasts);
  });
  // UI-24: signed in on this page (not when it loaded): bring in the user's prefs, reloading if they differ from this browser's.
  $effect(() => {
    if (!session.ready) return;
    if (!session.authenticated) forgetPrefs();
    else if (!prefsPulled() && !session.mustChangePassword) pullPrefs().then((changed) => changed && location.reload(), () => {});
  });

  // REQ-15: a tapped message asks for a window that isn't playing a video, then opens its page there
  navigator.serviceWorker?.addEventListener('message', ({ data, ports }: MessageEvent<{ free?: boolean; open?: string }>) => {
    if (data.free && !route.path.startsWith('/watch/') && !document.querySelector('dialog[open] video')) ports[0].postMessage(true);
    if (data.open) openView(data.open);
  });

  // Where the current session may be: setup until an account exists, login until signed in (AUTH-02, AUTH-03).
  $effect(() => {
    if (!session.ready) return;
    const path = route.path;
    if (session.setupRequired) {
      if (path !== '/setup') navigate('/setup', true, true);
    } else if (!session.authenticated) {
      if (path !== '/login' && path !== '/invite' && path !== '/password' && path !== '/guest') {
        sessionStorage.setItem(returnKey, location.pathname + location.search + location.hash);
        navigate('/login', true, true);
      }
    } else if (path === '/login' || (path === '/setup' && !session.wizard)) {
      const back = sessionStorage.getItem(returnKey) ?? '/';
      sessionStorage.removeItem(returnKey);
      navigate(back, true, true);
    }
  });

  // USERS-21: a user has My Media in place of Home and the libraries, and no other admin pages.
  const elsewhere = $derived(session.role === 'user' && route.path !== '/invite' && route.path !== '/password' && route.path !== '/guest' && (route.path === '/' || userPath(route.path) !== route.path));
  $effect(() => {
    if (!elsewhere || !session.authenticated || session.mustChangePassword) return;
    if (route.path !== '/') navigate(route.path, true, true);
    else loadSources().catch(() => {}).finally(() => route.path === '/' && navigate(mediaHome(sources.list?.map((s) => s.app) ?? []) || '/media', true, true));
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
  const mediaMatch = $derived(route.path.match(/^\/media\/movie\/([0-9a-f-]{36})\/(\d+)$/)); // MEDIA-11
  const historyMatch = $derived(route.path.match(/^\/users\/(\d+)\/history$/)); // USERS-43
  const personMatch = $derived(route.path.match(/^\/media\/person\/(\d+)$/)); // MEDIA-44
  const listMatch = $derived(route.path.match(/^\/media\/list\/(\d+)$/)); // MEDIA-47
  const showMatch = $derived(route.path.match(/^\/media\/show\/([0-9a-f-]{36})\/(\d+)(?:\/(\d+))?$/)); // MEDIA-12
  const musicMatch = $derived(route.path.match(/^\/media\/music\/([0-9a-f-]{36})\/(\d+)(?:\/(\d+))?$/)); // USERS-27, 28
  const watchMatch = $derived(route.path.match(/^\/watch\/(sonarr|radarr)\/([0-9a-f-]{36})\/(\d+)$/)); // WATCH-01
  const libraryMatch = $derived(route.path.match(/^\/(sonarr|radarr|lidarr)\/([0-9a-f-]{36})(?:\/(\d+))?(?:\/(\d+))?$/)); // LIB-02, LIB-04, LIB-06
</script>

<svelte:window onclick={interceptLinks} />

{#snippet page(load: Lazy, props: Record<string, unknown> = {})}
  {#await load()}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:then { default: Page }}
    <Page {...props} />
  {:catch}
    <p class="error" role="alert">This page couldn't load. RnHuntarr may have been updated or be out of reach.
      <button type="button" onclick={() => location.reload()}>Reload</button></p>
  {/await}
{/snippet}

<Remote />
{#if loadError && (savedSongs().length || savedVideos().length)}
  {@render page(lazy.Offline)}
{:else if loadError}
  <main class="center"><p class="error" role="alert">{loadError}
    <button type="button" onclick={() => location.reload()}>Try again</button></p></main>
{:else if !session.ready}
  <main class="center"><p class="muted">Loading…</p></main>
{:else if route.path === '/setup'}
  {@render page(lazy.Setup)}
{:else if route.path === '/login'}
  <Login />
{:else if route.path === '/invite'}
  {@render page(lazy.Invite)}
{:else if route.path === '/guest'}
  {@render page(lazy.Guest)}
{:else if route.path === '/password'}
  {@render page(lazy.ChoosePassword)}
{:else if session.authenticated && session.mustChangePassword}
  <NewPassword />
{:else if session.authenticated && watchMatch}
  <!-- no key: the next episode plays in the same <video>, which keeps full screen and the leave to play that a tap gave (WATCH-09) -->
  {@render page(lazy.Watch, { app: watchMatch[1], id: watchMatch[2], item: watchMatch[3] })}
{:else if session.authenticated}
  <Layout>
    {#key pageKey.n}
    {#if elsewhere}
      <div class="skeleton" role="status" aria-label="Loading"></div>
    {:else if route.path === '/'}
      {@render page(lazy.Home)}
    {:else if route.path === '/apps/sabnzbd'}
      {@render page(lazy.Sabnzbd)}
    {:else if route.path === '/apps/profilarr'}
      {@render page(lazy.Profilarr)}
    {:else if route.path === '/apps/prowlarr'}
      {@render page(lazy.Prowlarr)}
    {:else if route.path === '/apps/plex'}
      {@render page(lazy.Plex)}
    {:else if appMatch && apps[appMatch[1]]}
      {#key appMatch[1]}
        {@render page(lazy.AppPage, { app: appMatch[1] as AppName })}
      {/key}
    {:else if calendarMatch}
      {#key route.path}
        {@render page(lazy.Calendar, { app: calendarMatch[1], id: calendarMatch[2] })}
      {/key}
    {:else if libraryMatch}
      {@const [, app, id, a, b] = libraryMatch}
      {#key route.path}
        {#if app === 'sonarr'}
          {#if b}{@render page(lazy.SonarrSeason, { id, seriesId: a, season: b })}{:else if a}{@render page(lazy.SonarrShow, { id, seriesId: a })}{:else}{@render page(lazy.SonarrShows, { id })}{/if}
        {:else if app === 'radarr' && !b}
          {#if a}{@render page(lazy.RadarrMovie, { id, movieId: a })}{:else}{@render page(lazy.RadarrMovies, { id })}{/if}
        {:else if app === 'lidarr'}
          {#if b}{@render page(lazy.LidarrAlbum, { id, artistId: a, albumId: b })}{:else if a}{@render page(lazy.LidarrArtist, { id, artistId: a })}{:else}{@render page(lazy.LidarrArtists, { id })}{/if}
        {:else}
          <Placeholder title="Not found" missing />
        {/if}
      {/key}
    {:else if route.path === '/user' && session.mode === 'login'}
      {@render page(lazy.User)}
    {:else if route.path === '/tv' && session.username}
      {@render page(lazy.LetTvIn)}
    {:else if historyMatch && session.mode === 'login' && session.role === 'admin'}
      {#key route.path}{@render page(lazy.MediaHistory, { of: Number(historyMatch[1]) })}{/key}
    {:else if route.path === '/users' && session.mode === 'login' && session.role === 'admin'}
      {@render page(lazy.Users)}
    {:else if route.path === '/liked' || route.path === '/rated' || route.path === '/recent' || route.path === '/saved' || route.path === '/disliked' || route.path === '/skipped-artists' || route.path === '/skipped-albums' || /^\/queues(\/\d+)?$/.test(route.path)}
      {@render page(lazy.MySongs, { path: route.path })}
    {:else if route.path === '/media'}
      {@render page(lazy.MediaHome)}
    {:else if route.path === '/media/movies'}
      {@render page(lazy.MediaGrid, { kind: 'movie' })}
    {:else if route.path === '/media/shows'}
      {@render page(lazy.MediaGrid, { kind: 'show' })}
    {:else if route.path === '/media/list'}
      {@render page(lazy.MediaGrid, { kind: 'list' })}
    {:else if listMatch}
      {#key listMatch[1]}{@render page(lazy.MediaGrid, { kind: 'list', list: Number(listMatch[1]) })}{/key}
    {:else if route.path === '/media/history'}
      {@render page(lazy.MediaHistory)}
    {:else if route.path === '/media/viewing'}
      {@render page(lazy.MediaViewing)}
    {:else if route.path === '/media/albums'}
      {@render page(lazy.MediaAlbums)}
    {:else if route.path === '/media/listening/days'}
      {@render page(lazy.MediaListenedDays)}
    {:else if route.path === '/media/listening'}
      {@render page(lazy.MediaListening)}
    {:else if route.path === '/media/downloads'}
      {@render page(lazy.MediaDownloads)}
    {:else if route.path === '/media/pick'}
      {@render page(lazy.MediaPick)}
    {:else if route.path === '/media/year'}
      {@render page(lazy.MediaYear)}
    {:else if route.path === '/media/wake-up'}
      {@render page(lazy.MediaWakeUps)}
    {:else if route.path === '/media/nights'}
      {@render page(lazy.MediaNights)}
    {:else if route.path === '/media/moments'}
      {@render page(lazy.MediaMoments)}
    {:else if route.path === '/media/listen'}
      {@render page(lazy.MediaListen)}
    {:else if route.path === '/media/thumbs'}
      {@render page(lazy.MediaThumbs)}
    {:else if route.path === '/media/following'}
      {@render page(lazy.MediaFollowing)}
    {:else if route.path === '/media/calendar'}
      {@render page(lazy.MediaCalendar)}
    {:else if route.path === '/media/collections'}
      {@render page(lazy.MediaCollections)}
    {:else if route.path === '/media/problems'}
      {@render page(lazy.MediaProblems)}
    {:else if route.path === '/media/requests'}
      {@render page(lazy.MediaRequests)}
    {:else if route.path === '/media/messages'}
      {@render page(lazy.MediaMessages)}
    {:else if route.path === '/media/music'}
      {@render page(lazy.MediaMusic)}
    {:else if musicMatch}
      {@const [, id, artistId, albumId] = musicMatch}
      {#key route.path}{#if albumId}{@render page(lazy.MediaAlbum, { id, artistId, albumId })}{:else}{@render page(lazy.MediaArtist, { id, artistId })}{/if}{/key}
    {:else if showMatch}
      <!-- a season is a choice on the page, not a page of its own -->
      {#key `${showMatch[1]}/${showMatch[2]}`}{@render page(lazy.MediaShow, { id: showMatch[1], seriesId: showMatch[2], season: showMatch[3] })}{/key}
    {:else if personMatch}
      {#key route.path}{@render page(lazy.MediaPerson, { id: personMatch[1] })}{/key}
    {:else if mediaMatch}
      {#key route.path}{@render page(lazy.MediaMovie, { id: mediaMatch[1], movieId: mediaMatch[2] })}{/key}
    {:else if route.path === '/jobs'}
      {@render page(lazy.Jobs)}
    {:else if route.path === '/calendar'}
      {@render page(lazy.Calendar)}
    {:else if route.path === '/cleanup'}
      {@render page(lazy.Cleanup)}
    {:else if route.path === '/performance'}
      {@render page(lazy.Performance)}
    {:else if route.path === '/scheduling'}
      {@render page(lazy.Scheduling)}
    {:else if route.path === '/settings'}
      {@render page(lazy.Settings)}
    {:else if route.path === '/logs'}
      {@render page(lazy.Logs)}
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
