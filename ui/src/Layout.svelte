<script lang="ts">
  import type { Snippet } from 'svelte';
  import { get } from './lib/api';
  import { route } from './lib/router.svelte';
  import { session, logout } from './lib/session.svelte';
  // Bootstrap Icons (MIT), drawn as a CSS mask so they take the text colour without rendering raw SVG markup.
  import tv from 'bootstrap-icons/icons/tv.svg?url';
  import film from 'bootstrap-icons/icons/film.svg?url';
  import music from 'bootstrap-icons/icons/music-note-beamed.svg?url';
  import download from 'bootstrap-icons/icons/cloud-arrow-down.svg?url';

  let { children }: { children: Snippet } = $props();
  let menuOpen = $state(false);
  let version = $state('');

  get<{ version: string }>('/api/system/info')
    .then((info) => (version = info.version.split('+')[0]))
    .catch(() => {});

  const apps = [
    ['/apps/sonarr', 'Sonarr', tv],
    ['/apps/radarr', 'Radarr', film],
    ['/apps/lidarr', 'Lidarr', music],
    ['/apps/sabnzbd', 'SABnzbd', download],
  ];
  const links = $derived([
    ['/swaparr', 'Swaparr'],
    ['/history', 'History'],
    ['/logs', 'Logs'],
    ['/scheduling', 'Scheduling'],
    ['/settings', 'Settings'],
    // AUTH-05 / UI-01: no user menu in the bypass modes
    ...(session.mode === 'login' ? [['/user', 'User']] : []),
  ]);

  $effect(() => {
    route.path; // close the mobile menu after navigating
    menuOpen = false;
  });
</script>

<div class="shell">
  <header class="topbar">
    <button class="menu" aria-label="Menu" aria-expanded={menuOpen} onclick={() => (menuOpen = !menuOpen)}>☰</button>
    <span class="brand">rn-huntarr</span>
  </header>

  <nav class="sidebar" class:open={menuOpen} aria-label="Main">
    <a class="brand" href="/">rn-huntarr</a>
    <a href="/" class:active={route.path === '/'}>Home</a>
    <span class="group">Apps</span>
    {#each apps as [href, label, icon] (href)}
      <a class="sub" {href} class:active={route.path === href}><span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{label}</a>
    {/each}
    {#each links as [href, label] (href)}
      <a {href} class:active={route.path === href}>{label}</a>
    {/each}
    <div class="footer">
      {#if session.mode === 'login' && session.username}
        <span class="muted">{session.username}</span>
        <button class="link" onclick={() => logout()}>Sign out</button>
      {/if}
      <span class="muted small">v{version}</span>
    </div>
  </nav>

  {#if menuOpen}
    <button class="scrim" aria-label="Close menu" onclick={() => (menuOpen = false)}></button>
  {/if}

  <main class="content">
    {@render children()}
  </main>
</div>
