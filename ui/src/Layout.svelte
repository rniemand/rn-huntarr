<script lang="ts">
  import type { Snippet } from 'svelte';
  import { get } from './lib/api';
  import { route } from './lib/router.svelte';
  import { session, logout } from './lib/session.svelte';
  import { tv, film, music, download, github, docker, sun, moon, signOut, search } from './lib/icons';
  import IconButton from './components/IconButton.svelte';
  import GlobalSearch from './components/GlobalSearch.svelte';
  import { theme, toggleTheme } from './lib/theme.svelte';

  let { children }: { children: Snippet } = $props();
  let menuOpen = $state(false);
  let globalSearch: GlobalSearch;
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
  const projectLinks = [
    ['https://github.com/rniemand/rn-huntarr', 'GitHub', github],
    ['https://hub.docker.com/repository/docker/niemandr/rn-huntarr', 'Docker Hub', docker],
  ];
  const links = $derived([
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
    <span class="brand">RnHuntarr</span>
    <IconButton icon={search} label="Search" onclick={() => globalSearch.show()} />
  </header>

  <nav class="sidebar" class:open={menuOpen} aria-label="Main">
    <a class="brand" href="/">RnHuntarr</a>
    <a href="/" class:active={route.path === '/'}>Home</a>
    <button type="button" class="nav-search" onclick={() => { menuOpen = false; globalSearch.show(); }}>
      <span class="icon" aria-hidden="true" style:mask-image={`url("${search}")`}></span>Search<kbd class="muted small">Ctrl Space</kbd>
    </button>
    <span class="group">Apps</span>
    {#each apps as [href, label, icon] (href)}
      <a class="sub" {href} class:active={route.path === href}><span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{label}</a>
    {/each}
    {#each links as [href, label] (href)}
      <a {href} class:active={route.path === href}>{label}</a>
    {/each}
    <div class="footer">
      <!-- UI-10: project links, opened in a new tab. -->
      <div class="project-links">
        {#each projectLinks as [href, label, icon] (href)}
          <a {href} target="_blank" rel="noopener noreferrer"><span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{label}</a>
        {/each}
        <span class="version muted small">v{version}</span>
      </div>
      <!-- UI-13: light/dark toggle; the label names the theme it switches to. -->
      <button class="theme" onclick={toggleTheme}>
        <span class="icon" aria-hidden="true" style:mask-image={`url("${theme.light ? moon : sun}")`}></span>{theme.light ? 'Dark mode' : 'Light mode'}
      </button>
      {#if session.mode === 'login' && session.username}
        <div class="user">
          <span class="muted">{session.username}</span>
          <IconButton icon={signOut} label="Sign out" onclick={() => logout()} />
        </div>
      {/if}
    </div>
  </nav>

  {#if menuOpen}
    <button class="scrim" aria-label="Close menu" onclick={() => (menuOpen = false)}></button>
  {/if}

  <GlobalSearch bind:this={globalSearch} />

  <main class="content">
    {@render children()}
  </main>
</div>
