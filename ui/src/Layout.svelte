<script lang="ts">
  import { tick, type Snippet } from 'svelte';
  import { MediaQuery } from 'svelte/reactivity';
  import { get } from './lib/api';
  import { untrack } from 'svelte';
  import { toast } from './lib/toast.svelte';
  import { navigate, route } from './lib/router.svelte';
  import { mySongs } from './lib/playlists.svelte';
  import { playContinuous } from './lib/player.svelte';
  import { session, logout } from './lib/session.svelte';
  import { tv, film, music, download, sliders, binoculars, github, docker, sun, moon, themeSystem, signOut, switchUser, continuous, search, home, logs, scheduling, settings, user, users, playlist, jobs, library, media, cleanup, calendar, add } from './lib/icons';
  import type { InstanceStatus } from './lib/settings';
  import { encoding, loadEncoding } from './lib/encoding.svelte';
  import { appLevel, loadHealth } from './lib/health.svelte';
  import HealthDialog from './components/HealthDialog.svelte';
  import { poller } from './lib/poll';
  import { mediaHome } from './lib/userPaths';
  import { loadSources, sources } from './lib/titles.svelte';
  import { loadProblems, problems, solvedText, unseen } from './lib/problems.svelte';
  import { loadRequests, news, newsText } from './lib/requests.svelte';
  import { mediaNews, newsLabel } from './lib/mediaNews.svelte';
  import IconButton from './components/IconButton.svelte';
  import Bell from './components/Bell.svelte';
  import SwitchAccount from './components/SwitchAccount.svelte';
  import Who from './components/Who.svelte';
  import { inbox, loadUnread, readAbout } from './lib/inbox.svelte';
  import GlobalSearch from './components/GlobalSearch.svelte';
  import SongMenu from './components/SongMenu.svelte';
  import TracelessSign from './components/TracelessSign.svelte';
  import ConnectionBanner from './components/ConnectionBanner.svelte';
  import { downloadAlerts, watchDownloads } from './lib/downloadAlerts.svelte';
  import PlayerBar from './components/PlayerBar.svelte';
  import CastBar from './components/CastBar.svelte';
  import WhatsNew from './components/WhatsNew.svelte';
  import Toasts from './components/Toasts.svelte';
  import Modal from './components/Modal.svelte';
  import LoadWidget from './components/LoadWidget.svelte';
  import { theme, toggleTheme } from './lib/theme.svelte';
  import { formatCount } from './lib/count';

  let { children }: { children: Snippet } = $props();
  let menuOpen = $state(false);
  // MOB-19: below 768 px the sidebar is a slide-in menu; while it's closed it is only moved off-screen, so it's made inert
  const narrow = new MediaQuery('max-width: 768px');
  // UI-16, UI-58: on desktop the Apps and Configuration groups fold away, remembered in this browser; the phone menu always lists them.
  type Group = 'apps' | 'config';
  const groupKey = (group: Group) => `rn-huntarr.sidebar.${group}-collapsed`;
  const collapsed = $state({ apps: localStorage.getItem(groupKey('apps')) === 'true', config: localStorage.getItem(groupKey('config')) === 'true' });
  function toggleGroup(group: Group) {
    collapsed[group] = !collapsed[group];
    localStorage.setItem(groupKey(group), String(collapsed[group]));
  }
  let menuButton: HTMLButtonElement;
  let sidebar: HTMLElement;
  let globalSearch: GlobalSearch;
  let switcher: SwitchAccount;
  let version = $state('');
  const admin = session.role === 'admin'; // USERS-20, 23: the rest is not shown to users, nor asked for

  if (admin) get<{ version: string }>('/api/system/info')
    .then((info) => (version = info.version.split('+')[0]))
    .catch(() => {});

  // UPD-01: the server asks Docker Hub at most once a day
  let newer = $state<{ version: string | null; changes: string[] } | null>(null);
  let showNew = $state(false); // UPD-02
  const updatePoll = poller(async () => (newer = await get<NonNullable<typeof newer>>('/api/system/new-version')), 3600_000);
  $effect(() => (admin ? updatePoll.start() : undefined));

  const apps = [
    ['/apps/sonarr', 'Sonarr', tv],
    ['/apps/radarr', 'Radarr', film],
    ['/apps/lidarr', 'Lidarr', music],
    ['/apps/sabnzbd', 'SABnzbd', download],
    ['/apps/profilarr', 'Profilarr', sliders],
    ['/apps/prowlarr', 'Prowlarr', binoculars],
    ['/apps/plex', 'Plex', library],
  ];
  // UI-18: each app's media browser, for its primary instance (HOME-01); read again on navigation, as instances can change.
  let libraries = $state<Record<string, string>>({});
  let mediaPath = $state(''); // MEDIA-01, USERS-25: with an enabled Sonarr or Radarr, or only a Lidarr
  $effect(() => {
    route.path;
    (admin ? get<InstanceStatus[]>('/api/status') : loadSources().then(() => sources.list!.map((s) => ({ ...s, enabled: true })))).then((all) => {
      const found: Record<string, string> = {};
      for (const i of all) if (i.primary || !found[`/apps/${i.app}`]) found[`/apps/${i.app}`] = `/${i.app}/${i.instance_id}`;
      libraries = found;
      mediaPath = mediaHome(all.filter((i) => i.enabled).map((i) => i.app));
    }).catch(() => {});
  });
  // UI-63: the apps set up so far; the others wait behind "Connect more apps". Null until known, or if that can't be read: all show.
  let connected = $state<string[] | null>(null);
  let moreApps = $state(false);
  $effect(() => {
    route.path; // read again on navigation, as above
    moreApps = false;
    if (admin) Promise.all([get<{ app: string }[]>('/api/status'), get<unknown[]>('/api/sabnzbd/instances'),
      get<{ api_url: string }>('/api/profilarr/settings'), get<{ api_url: string }>('/api/prowlarr/settings'),
      get<{ api_url: string }>('/api/plex/settings')])
      .then(([arrs, sab, profilarr, prowlarr, plex]) => (connected = [...arrs.map((i) => i.app), ...(sab.length ? ['sabnzbd'] : []),
        ...(profilarr.api_url ? ['profilarr'] : []), ...(prowlarr.api_url ? ['prowlarr'] : []), ...(plex.api_url ? ['plex'] : [])])).catch(() => {});
  });
  const unconnected = $derived(connected?.length ? apps.filter(([href]) => !connected!.includes(href.slice('/apps/'.length)) && route.path !== href) : []);
  // UI-61: an app's library pages (its shows, movies or artists and its calendar) belong to its row
  const browsing = (href: string) => route.path.startsWith(`${href.slice('/apps'.length)}/`);
  const projectLinks = [
    ['https://github.com/rniemand/rn-huntarr', 'GitHub', github],
    ['https://hub.docker.com/repository/docker/niemandr/rn-huntarr', 'Docker Hub', docker],
  ];
  // ENC-07: the job queue's count
  const jobsPoll = poller(() => loadEncoding(), 15000);
  if (admin) jobsPoll.run();
  $effect(() => (admin ? jobsPoll.start() : undefined));
  const jobCount = $derived(encoding.queued + encoding.running);
  // HEALTH-05: the apps' own problems; the server checks every 5 minutes, so a minute here is plenty.
  const healthPoll = poller(() => loadHealth(), 60000);
  if (admin) healthPoll.run();
  $effect(() => (admin ? healthPoll.start() : undefined));

  // REQ-03: how many wait for an answer; without other accounts nobody asks
  const requestsPoll = poller(() => loadRequests(), 60000);
  const answers = session.mode === 'login';
  if (answers) requestsPoll.run();
  $effect(() => (answers ? requestsPoll.start() : undefined));
  // NOTIFY-23
  const messagesPoll = poller(() => loadUnread(), 60000);
  messagesPoll.run();
  $effect(() => messagesPoll.start());
  let [seenOn, seenOf] = ['', 0];
  $effect(() => { // NOTIFY-24: once for each page, and again when one comes in
    const [path, unread] = [route.path, inbox.unread];
    const again = unread > (path === seenOn ? seenOf : 0);
    [seenOn, seenOf] = [path, unread];
    if (again) readAbout(path).catch(() => {});
  });
  // PROB-02/04: open problems for an admin, solved ones for whoever reported them
  const problemsPoll = poller(() => loadProblems(), 60000);
  problemsPoll.run();
  $effect(() => problemsPoll.start());
  const solved = $derived(unseen(problems.list ?? []));
  const fromMedia = $derived(mediaNews(admin));
  const asked = $derived(fromMedia.requests + fromMedia.open + fromMedia.solved + (fromMedia.written ?? 0));
  // REQ-08: said once while the app is open; the count stays until they look
  const told = new Set<number>();
  $effect(() => {
    if (admin || route.path === '/media/requests') return;
    const fresh = news().filter((r) => !told.has(r.id));
    if (!fresh.length) return;
    for (const r of fresh) told.add(r.id);
    untrack(() => toast(newsText(fresh), true, { label: 'Show', run: () => navigate('/media/requests') }));
  });

  const heard = new Set<number>();
  $effect(() => {
    if (route.path === '/media/problems') return;
    const fresh = solved.filter((p) => !heard.has(p.id));
    if (!fresh.length) return;
    for (const p of fresh) heard.add(p.id);
    untrack(() => toast(solvedText(fresh), true, { label: 'Show', run: () => navigate('/media/problems') }));
  });

  const songs = $derived([mySongs.path, 'My Songs', playlist]); // LIKE-04: liked, disliked, playlists; QUEUE-07: the one last open
  const myMedia = $derived(mediaPath ? [[mediaPath, 'My Media', media]] : []); // MEDIA-01
  const links = $derived(!admin ? [...myMedia, songs, ['/user', 'Account', user]] : [
    songs,
    ...myMedia,
    ...(mediaPath === '/media' ? [['/cleanup', 'Clean up', cleanup]] : []), // CLEAN-01
    ['/jobs', 'Jobs', jobs],
  ]);
  const configLinks = $derived([ // UI-58
    ['/settings', 'Settings', settings],
    ['/logs', 'Logs', logs],
    ['/scheduling', 'Scheduling', scheduling],
    ...(session.mode === 'login' ? [['/users', 'Users', users]] : []), // USERS-12
    ...(session.mode === 'login' ? [['/user', 'Account', user]] : []), // UI-21: only with a sign-in
  ]);

  const homePath = $derived((!admin && mediaPath) || '/');

  // PLAY-34: from the whole library of the primary Lidarr
  const lidarrId = $derived(libraries['/apps/lidarr']?.split('/')[2]);
  let starting = $state(false);
  async function startPlaying() {
    starting = true;
    await playContinuous(lidarrId);
    starting = false;
    if (menuOpen) closeMenu(); // the player is behind it
  }

  $effect(() => {
    route.path; // close the mobile menu after navigating
    menuOpen = false;
  });

  $effect(() => {
    document.documentElement.style.overflow = menuOpen && narrow.current ? 'hidden' : ''; // the page doesn't scroll behind the menu
  });

  async function openMenu() {
    menuOpen = true;
    await tick();
    sidebar.querySelector<HTMLElement>('a, button')?.focus();
  }

  function closeMenu() {
    menuOpen = false;
    menuButton.focus();
  }

  // UI-50: a new page takes the focus, so the keyboard and a screen reader start there and not at the link that went away.
  let content: HTMLElement;
  let lastPath = route.path;
  $effect(() => {
    if (route.path === lastPath) return;
    lastPath = route.path;
    tick().then(() => content?.focus({ preventScroll: true }));
  });

  let topbarHeight = $state(0); // the phone top bar (0 on desktop, where it's hidden): the player sticks just below it
  $effect(() => (admin && downloadAlerts.on ? watchDownloads() : undefined)); // UI-39

</script>

<svelte:window onkeydown={(e) => e.key === 'Escape' && menuOpen && closeMenu()} />

<button type="button" class="skip" onclick={() => content.focus()}>Skip to content</button>
<div class="shell">
  <header class="topbar" bind:offsetHeight={topbarHeight}>
    <button class="menu" bind:this={menuButton} aria-label="Menu" aria-expanded={menuOpen} onclick={() => (menuOpen ? closeMenu() : openMenu())}>☰</button>
    <span class="brand">RnHuntarr</span>
    <Bell />
    <IconButton icon={home} label="Home" href={homePath} sameTab /><!-- always one tap from Home, without opening the menu -->
    <IconButton icon={search} label="Search" onclick={() => globalSearch.show()} />
  </header>

  <nav class="sidebar" class:open={menuOpen} bind:this={sidebar} aria-label="Main" inert={narrow.current && !menuOpen}>
    <!-- UI-20: search sits beside the name, icon only (like Sign out) -->
    <div class="brand-row">
      <a class="brand" href={homePath}>RnHuntarr</a>
      {#if !narrow.current}<Bell plain />{/if}
      <IconButton plain icon={search} label="Search (/ or Ctrl+Space)" onclick={() => { menuOpen = false; globalSearch.show(); }} />
    </div>
    {#if admin}
    <a class="item" href="/" class:active={route.path === '/'}><span class="icon" aria-hidden="true" style:mask-image={`url("${home}")`}></span>Home</a>
    {#snippet heading(group: Group, label: string)}
      {#if narrow.current}
        <span class="group">{label}</span>
      {:else}
        <button type="button" class="group group-toggle" aria-expanded={!collapsed[group]} onclick={() => toggleGroup(group)}>{label}<span class="chev" aria-hidden="true"></span></button>
      {/if}
    {/snippet}
    {#snippet appRow(href: string, label: string, icon: string)}
        {@const level = appLevel(href.slice('/apps/'.length))}
        {@const lib = libraries[href]}
        <div class="app-row" class:linked={!!lib} class:browsing={browsing(href)}>
          <a class="sub" {href} class:active={route.path === href || browsing(href)}><span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{label}{#if level}<span
            class="health-dot {level}" role="img" aria-label={level === 'error' ? 'has errors' : 'has warnings'} title={`${label} reports ${level === 'error' ? 'errors' : 'warnings'}`}></span>{/if}</a>
          <!-- beside the link: a link can't sit inside a link -->
          {#if lib}<IconButton plain icon={library} label={`Browse the ${label} library`} href={lib} sameTab />{/if}
        </div>
    {/snippet}
    {@render heading('apps', 'Apps')}
    {#each apps.filter((a) => !unconnected.includes(a)) as [href, label, icon] (href)}
      <!-- collapsed: the app you're on still shows -->
      {#if narrow.current || !collapsed.apps || route.path === href}
        {@render appRow(href, label, icon)}
      {/if}
    {/each}
    <!-- LIB-67: every app's releases, so it sits with the apps -->
    {#if mediaPath && (narrow.current || !collapsed.apps)}
      <a class="sub" href="/calendar" class:active={route.path === '/calendar'}><span class="icon" aria-hidden="true" style:mask-image={`url("${calendar}")`}></span>Calendar</a>
    {/if}
    {#if unconnected.length && (narrow.current || !collapsed.apps)}
      <button type="button" class="more-apps" aria-expanded={moreApps} onclick={() => (moreApps = !moreApps)}><span class="icon" aria-hidden="true" style:mask-image={`url("${add}")`}></span>Connect more apps</button>
      {#if moreApps}{#each unconnected as [href, label, icon] (href)}{@render appRow(href, label, icon)}{/each}{/if}
    {/if}
    <!-- UI-19: with the apps folded away, their media browsers and the calendar stay one click away -->
    {#if !narrow.current && collapsed.apps && Object.keys(libraries).length}
      <div class="lib-row">
        {#each [['Lidarr', music], ['Radarr', film], ['Sonarr', tv]] as [label, icon] (label)}
          {@const lib = libraries[`/apps/${label.toLowerCase()}`]}
          {#if lib}<span class="lib" class:active={browsing(`/apps/${label.toLowerCase()}`)}><IconButton plain {icon} label={`Browse the ${label} library`} href={lib} sameTab /></span>{/if}
        {/each}
        {#if mediaPath}<span class="lib" class:active={route.path === '/calendar'}><IconButton plain icon={calendar} label="Calendar" href="/calendar" sameTab /></span>{/if}
      </div>
    {/if}
    {@render heading('config', 'Configuration')}
    {#each configLinks as [href, label, icon] (href)}
      {#if narrow.current || !collapsed.config || route.path === href}
        <a class="sub" {href} class:active={route.path === href}><span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{label}</a>
      {/if}
    {/each}
    {/if}
    {#snippet link(href: string, label: string, icon: string)}
      <a class="item" {href} class:active={route.path === href || (href === mediaPath && /^\/media(\/|$)/.test(route.path)) || (href === mySongs.path && /^\/(liked|rated|recent|saved|disliked|skipped|queues)/.test(route.path))}><span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{label}{#if href === '/jobs' && jobCount > 0}<span class="badge count" aria-label={`${formatCount(jobCount)} waiting or running`}>{formatCount(jobCount)}</span>{:else if href === mediaPath && asked > 0}<span class="badge count" aria-label={newsLabel(fromMedia, admin)}>{formatCount(asked)}</span>{/if}</a>
    {/snippet}
    {#each links as [href, label, icon] (href)}
      {#if href === mySongs.path}
        <div class="app-row">
          {@render link(href, label, icon)}
          {#if lidarrId}<IconButton plain icon={continuous} label="Continuous play: random songs from your library, non-stop" busy={starting} onclick={startPlaying} />{/if}
        </div>
      {:else}
        {@render link(href, label, icon)}
      {/if}
    {/each}
    <div class="footer">
      {#if admin}<LoadWidget />{/if}<!-- SYS-01 -->
      {#if newer?.version}<!-- UPD-01 -->
        <div class="project-links"><button type="button" class="link update" title={`You have v${version}. Shows what is new and how to update`} onclick={() => (showNew = true)}><span class="icon" aria-hidden="true" style:mask-image={`url("${download}")`}></span>v{newer.version} is out</button></div>
      {/if}
      <!-- UI-10: project links, opened in a new tab. -->
      <div class="project-links">
        {#if admin}
        {#each projectLinks as [href, label, icon] (href)}
          <a {href} target="_blank" rel="noopener noreferrer"><span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{label}</a>
        {/each}
        <span class="version muted small">v{version}</span>
        {/if}
        <!-- UI-13/37: the theme (System, Light, Dark); a click moves to the next. It shares the Docker Hub link's row. -->
        <button class="theme" onclick={toggleTheme} title="Change the theme" aria-label={`Theme: ${theme.mode}. Change`}>
          <span class="icon" aria-hidden="true" style:mask-image={`url("${theme.mode === 'system' ? themeSystem : theme.mode === 'light' ? sun : moon}")`}></span>{theme.mode === 'system' ? 'System' : theme.mode === 'light' ? 'Light' : 'Dark'}
        </button>
      </div>
      {#if session.mode === 'login' && session.username}
        <div class="user">
          <a class="username" href="/user" class:active={route.path === '/user'} title="Your account"><Who name={session.username} /></a><!-- UI-21: the account page -->
          <IconButton plain icon={switchUser} label="Switch account" onclick={() => switcher.show()} /><!-- AUTH-11 -->
          <IconButton plain icon={signOut} label="Sign out" onclick={() => logout()} />
        </div>
      {/if}
    </div>
  </nav>

  {#if menuOpen}
    <button class="scrim" aria-label="Close menu" onclick={closeMenu}></button>
  {/if}

  <GlobalSearch bind:this={globalSearch} />
  <SwitchAccount bind:this={switcher} />
  <Toasts />
  <SongMenu />
  <HealthDialog />
  <!-- UPD-02 -->
  <Modal bind:open={showNew} title={`v${newer?.version} is out`}>
    <p class="muted">You have v{version}.</p>
    {#if newer?.changes.length}
      <h3>What is new</h3>
      <ul>{#each newer.changes as c, i (i)}<li>{c}</li>{/each}</ul>
    {/if}
    <p><a href="https://github.com/rniemand/rn-huntarr/blob/main/docs/guide/installation.md#updating-and-backups" target="_blank" rel="noopener noreferrer">How to update</a></p>
  </Modal>

  <main class="content" tabindex="-1" bind:this={content} inert={menuOpen && narrow.current} style:--topbar-height={`${topbarHeight}px`}>
    <ConnectionBanner />
    <TracelessSign />
    <PlayerBar />
    <CastBar />
    <WhatsNew />
    {@render children()}
  </main>
</div>
