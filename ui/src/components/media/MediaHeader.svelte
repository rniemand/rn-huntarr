<script lang="ts">
  import type { Snippet } from 'svelte';
  import { search } from '../../lib/media';
  import { route } from '../../lib/router.svelte';
  import { message } from '../../lib/api';
  import { loadSources, sources, titles } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import MediaTiles from './MediaTiles.svelte';
  import { formatCount } from '../../lib/count';

  // MEDIA-02/10: My Media's links and search box. While something is searched, the results stand in for the page.
  let { children }: { children: Snippet } = $props();
  // USERS-25: Music once there is a Lidarr; alone without a Sonarr or Radarr
  const has = (...apps: string[]) => !!sources.list?.some((s) => apps.includes(s.app));
  const videos = $derived(!sources.list || has('sonarr', 'radarr') || !has('lidarr'));
  const links = $derived([...(videos ? [['/media', 'Home'], ['/media/movies', 'Movies'], ['/media/shows', 'Shows']] : []),
    ...(has('lidarr') ? [['/media/music', 'Music']] : []), ...(videos ? [['/media/list', 'My List']] : [])]);
  $effect(() => void loadSources().catch(() => {})); // the links stay as they were
  const title = $derived(route.path.match(/^\/media\/(movie|show|music)\//)?.[1]); // a title's page is under its grid's link
  const here = $derived(title === 'music' ? '/media/music' : title ? `/media/${title}s` : route.path);

  // in the address, so Back from a title and a reload keep it, and the side panel's link opens the page without it
  let text = $state(new URLSearchParams(location.search).get('q') ?? '');
  $effect(() => {
    const url = new URL(location.href);
    if (text.trim()) url.searchParams.set('q', text);
    else url.searchParams.delete('q');
    if (url.href !== location.href) history.replaceState(history.state, '', url);
  });
  const searching = $derived(!!text.trim());
  $effect(() => {
    if (searching && !titles.data) titles.read.load().catch((e) => toast(message(e), false));
  });
  const found = $derived(search(titles.data?.titles ?? [], text));
</script>

<div class="media-head">
  <nav aria-label="My Media">
    {#each links as [href, label] (href)}
      <a {href} aria-current={here === href ? (title ? 'true' : 'page') : undefined} onclick={() => (text = '')}>{label}</a>
    {/each}
  </nav>
  {#if videos}
    <input type="search" placeholder="Search movies and shows" aria-label="Search movies and shows" bind:value={text}
      onkeydown={(e) => { if (e.key === 'Escape') text = ''; }} />
  {/if}
</div>

{#if searching && titles.data}
  <h1>Search</h1>
  <p class="muted small" role="status">{found.length ? `${formatCount(found.length)} ${found.length === 1 ? 'title' : 'titles'}` : `No movie or show has “${text.trim()}” in its title.`}</p>
  <MediaTiles titles={found} kinds />
{:else}
  {@render children()}
{/if}

<style>
  .media-head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.75rem 1rem; margin-bottom: 1.25rem; }
  nav { display: flex; gap: 0.25rem; overflow-x: auto; scrollbar-width: none; }
  nav a { flex: none; display: flex; align-items: center; min-height: 2.25rem; padding: 0 1rem; border-radius: 999px; color: var(--muted); font-weight: 600;
    text-decoration: none; transition: color var(--ease), background var(--ease); }
  nav a:focus-visible { outline-offset: -2px; }
  @media not ((hover: none) and (pointer: coarse)) { nav a:hover { color: var(--text); background: var(--hover); } }
  nav a[aria-current] { background: color-mix(in srgb, var(--accent) 18%, var(--panel)); color: var(--text); }
  input { flex: 0 1 20rem; min-width: 0; }
  @media (max-width: 768px) {
    nav a { min-height: 44px; }
    input { flex: 1 1 14rem; }
  }
</style>
