<script lang="ts">
  import { untrack, type Snippet } from 'svelte';
  import { almost } from '../../lib/library';
  import { search } from '../../lib/media';
  import { route } from '../../lib/router.svelte';
  import { message } from '../../lib/api';
  import { artists, loadSources, sources, titles } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import { problems } from '../../lib/problems.svelte';
  import { requests } from '../../lib/requests.svelte';
  import { mediaNews, problemsText, requestsText } from '../../lib/mediaNews.svelte';
  import { scrollFade } from '../../lib/poll';
  import { session } from '../../lib/session.svelte';
  import { loadPhoneVideos, phoneVideos } from '../../lib/phoneVideos.svelte';
  import { savedVideos } from '../../lib/savedVideos.svelte';
  import { songCount } from '../../lib/playlists.svelte';
  import PosterTile from '../PosterTile.svelte';
  import FoundMusic from './FoundMusic.svelte';
  import FoundLines from './FoundLines.svelte';
  import FoundPeople from './FoundPeople.svelte';
  import MediaTiles from './MediaTiles.svelte';
  import { formatCount } from '../../lib/count';

  // MEDIA-02/10/25: My Media's links and search box. While something is searched, the results stand in for the page.
  let { children }: { children: Snippet } = $props();
  // USERS-25: Music once there is a Lidarr; alone without a Sonarr or Radarr
  const has = (...apps: string[]) => !!sources.list?.some((s) => apps.includes(s.app));
  const videos = $derived(!sources.list || has('sonarr', 'radarr') || !has('lidarr'));
  const links = $derived([...(videos ? [['/media', 'Home'], ['/media/movies', 'Movies'], ['/media/shows', 'Shows']] : []),
    ...(has('lidarr') ? [['/media/music', 'Music']] : []), ...(videos ? [...(!sources.list || has('radarr') ? [['/media/collections', 'Collections']] : []), ['/media/list', 'My List'], ['/media/history', 'History']] : []),
    ...(session.role === 'user' ? [['/media/calendar', 'Calendar']] : []), // CAL-03: an admin's is in the side panel
    ...((session.role === 'user' || requests.list?.length) ? [['/media/requests', 'Requests']] : []),
    ...(videos && (problems.list?.length || route.path === '/media/problems') ? [['/media/problems', 'Problems']] : []),
    ...(videos && (phoneVideos.list?.length || savedVideos().length || route.path === '/media/downloads') ? [['/media/downloads', 'Downloads']] : [])]); // MEDIA-74; PROB-02, REQ-01: an admin has no use for it before someone asks
  $effect(() => { if (untrack(() => !phoneVideos.list)) loadPhoneVideos().catch(() => {}); });
  $effect(() => void loadSources().catch(() => {})); // the links stay as they were
  const title = $derived(route.path.match(/^\/media\/(movie|show|music)\//)?.[1]); // a title's page is under its grid's link
  const here = $derived(title === 'music' ? '/media/music' : title ? `/media/${title}s` : route.path === '/media/viewing' || route.path === '/media/thumbs' ? '/media/history' : route.path === '/media/listening' ? '/media/music' : route.path === '/media/following' && videos ? '/media/shows' : route.path.startsWith('/media/list/') ? '/media/list' : route.path);

  // MEDIA-48
  const fresh = $derived(mediaNews(session.role === 'admin'));
  const counts = $derived<Record<string, [number, string]>>({ '/media/requests': [fresh.requests, requestsText(fresh.requests, session.role === 'admin')],
    '/media/problems': [fresh.open + fresh.solved, problemsText(fresh)] });
  let nav: HTMLElement;
  $effect(() => { // on a phone the open page's link may be past the edge
    void links;
    const link = nav.querySelector<HTMLElement>('[aria-current]');
    if (link) nav.scrollLeft += link.getBoundingClientRect().left - nav.getBoundingClientRect().left - (nav.clientWidth - link.offsetWidth) / 2;
  });

  // in the address, so Back from a title and a reload keep it, and the side panel's link opens the page without it
  let text = $state(new URLSearchParams(location.search).get('q') ?? '');
  $effect(() => {
    const url = new URL(location.href);
    if (text.trim()) url.searchParams.set('q', text);
    else url.searchParams.delete('q');
    if (url.href !== location.href) history.replaceState(history.state, '', url);
  });
  const searching = $derived(!!text.trim());
  const music = $derived(has('lidarr'));
  let reading = $state(0);
  function read(kept: typeof titles | typeof artists) {
    reading++;
    kept.read.load().catch((e) => toast(message(e), false)).finally(() => reading--);
  }
  $effect(() => {
    if (searching && videos && !titles.data) untrack(() => read(titles));
  });
  $effect(() => {
    if (searching && music && !artists.data) untrack(() => read(artists));
  });
  let more = $state(''); // MEDIA-39: albums and songs
  let asking = $state(false);
  let people = $state(0); // MEDIA-60
  let naming = $state(false);
  let scenes = $state(0); // MEDIA-78
  let listening = $state(false);
  const all = $derived(videos ? (titles.data?.titles ?? []).filter((t) => t.here) : []);
  const allSingers = $derived(music ? (artists.data?.artists ?? []).map((a) => ({ ...a, title: a.name })) : []);
  const exact = $derived(search(all, text));
  const exactSingers = $derived(search(allSingers, text));
  // LIB-107: nothing has the words: what is named almost like them
  const none = $derived(!exact.length && !exactSingers.length && !more && !people && !scenes && !reading && !asking && !naming && !listening);
  const found = $derived(none ? almost(all, text) : exact);
  const singers = $derived(none ? almost(allSingers, text) : exactSingers);
  let guessed = $state(false); // albums named almost like it
  const parts = $derived(none ? [] : [found.length && `${formatCount(found.length)} ${found.length === 1 ? 'title' : 'titles'}`,
    singers.length && `${formatCount(singers.length)} ${singers.length === 1 ? 'artist' : 'artists'}`, more, people && `${people} ${people === 1 ? 'person' : 'people'}`,
    scenes && `${scenes} ${scenes === 1 ? 'scene' : 'scenes'}`].filter(Boolean));
  const kinds = $derived(!videos ? 'music' : music ? 'movies, shows and music' : 'movies and shows');
</script>

<div class="media-head">
  <nav aria-label="My Media" bind:this={nav} use:scrollFade>
    {#each links as [href, label] (href)}
      <a {href} aria-current={here === href ? (href === route.path ? 'page' : 'true') : undefined} onclick={() => (text = '')}>{label}{#if counts[href]?.[0]}<span class="badge count" aria-label={counts[href][1]}>{formatCount(counts[href][0])}</span>{/if}</a>
    {/each}
  </nav>
  <input type="search" placeholder={`Search ${kinds}`} aria-label={`Search ${kinds}`} bind:value={text}
    onkeydown={(e) => { if (e.key === 'Escape') text = ''; }} />
</div>

{#snippet singing()}
  {#if singers.length}
    <h2>Artists</h2>
    <div class="gallery small-tiles">
      {#each singers as a (`${a.instance_id}/${a.id}`)}
        <PosterTile square href={`/media/music/${a.instance_id}/${a.id}`} src={a.poster} title={a.name} subtitle={[songCount(a.songs), a.instance_name].filter(Boolean).join(' · ')} />
      {/each}
    </div>
  {/if}
  {#if music}<FoundMusic {text} guess={none} bind:found={more} bind:busy={asking} bind:guessed />{/if}
{/snippet}

{#if searching && (titles.data || artists.data)}
  <h1>Search</h1>
  <p class="muted small" role="status">{parts.length ? parts.join(' · ') : reading || asking || naming || listening ? 'Searching…' : found.length || singers.length || guessed ? `Nothing in ${kinds} has “${text.trim()}” in its name. Did you mean one of these?` : `Nothing in ${kinds} has “${text.trim()}” in its name.`}</p>
  <!-- what the page is about comes first -->
  {#if here === '/media/music'}{@render singing()}{/if}
  {#if found.length}
    {#if singers.length || more || guessed}<h2>Movies and shows</h2>{/if}
    <MediaTiles titles={found} kinds />
  {/if}
  {#if videos}<FoundPeople {text} bind:count={people} bind:busy={naming} /><FoundLines {text} bind:count={scenes} bind:busy={listening} />{/if}
  {#if here !== '/media/music'}{@render singing()}{/if}
  {#if session.role === 'user' && !reading}<!-- REQ-12 -->
    <p class="ask"><a href={`/media/requests?term=${encodeURIComponent(text.trim())}`} onclick={() => (text = '')}>Ask for “{text.trim()}”</a>{found.length ? ", if it isn't one of these" : ' to be added'}</p>
  {/if}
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
  .count { margin-left: 0.4rem; color: var(--accent); }
  .ask { margin-top: 1.25rem; }
  input { flex: 0 1 15rem; min-width: 0; }
  @media (max-width: 768px) {
    nav a { min-height: 44px; }
    input { flex: 1 1 14rem; }
  }
</style>
