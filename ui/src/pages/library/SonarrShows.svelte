<script module lang="ts">
  const filters: Record<string, string> = {}; // kept while the app is open, so coming back from an item keeps the search
</script>

<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { urlParam, setUrlParam } from '../../lib/url';
  import { untrack } from 'svelte';
  import { message } from '../../lib/api';
  import { Cached } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { cover, instanceName, matches, type ArrImage } from '../../lib/library';
  import IconButton from '../../components/IconButton.svelte';
  import * as icons from '../../lib/icons';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import Scrubber from '../../components/Scrubber.svelte';

  // LIB-02: a Sonarr instance's shows as a gallery of posters. LIB-18: each poster shows its season count (specials not counted).
  interface Series {
    id: number; title: string; year: number; network: string | null; monitored: boolean; images: ArrImage[] | null;
    seasons: { season_number: number }[] | null;
    statistics: { episode_file_count: number; episode_count: number } | null;
  }

  function seasonCount(s: Series) {
    const n = s.seasons?.filter((x) => x.season_number > 0).length ?? 0;
    return n ? `${n} season${n === 1 ? '' : 's'}` : '';
  }

  let { id }: { id: string } = $props();
  let name = $state('');
  let series = $state<Series[] | null>(null);
  let error = $state('');
  let filter = $state(urlParam('q') ?? untrack(() => filters[id] ?? '')); // the page is re-created for each id
  $effect(() => setUrlParam('q', filter.trim())); // UI-27
  $effect(() => {
    filters[id] = filter;
  });

  $effect(() => {
    instanceName(id, 'Sonarr').then((n) => (name = n)).catch(() => {});
    data.load().catch((e) => (error = message(e)));
  });
  // CACHE-02: painted from RnHuntarr's cache, then from Sonarr when that was stale.
  const data = new Cached<Series[]>(() => `/api/instances/${id}/series`, (s) => (series = s));
  const reload = () => data.load(true).catch((e) => (error = message(e)));
  let gallery = $state<HTMLDivElement>();
  const shown = $derived(visible(series ?? []).filter((s) => matches(s.title, filter)));
</script>

<div class="page-head">
  <h1>Sonarr library{#if name} <span class="muted">· {name}</span>{/if}</h1>
  <div class="tools">
    {#if series}
      <UnmonitoredToggle />
      <input type="search" placeholder="Filter shows" aria-label="Filter shows" bind:value={filter} />
    {/if}
    <IconButton icon={icons.refresh} label="Reload from Sonarr" busy={data.reloading} onclick={reload} />
    <IconButton icon={icons.calendar} label="Calendar" href={`/sonarr/${id}/calendar`} sameTab />
  </div>
</div>
<CacheNotice meta={data.meta} app="Sonarr" />

{#if error}
  <LoadError text={error} />
{:else if series === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <p class="muted small">{filter.trim() || !libraryPrefs.showUnmonitored ? `${shown.length} of ${series.length}` : series.length} shows</p>
  <Scrubber names={shown.map((s) => s.title)} items={gallery} label="Jump to shows by letter">
  <div class="gallery" bind:this={gallery}>
    {#each shown as s (s.id)}
      <PosterTile href={`/sonarr/${id}/${s.id}`} src={cover(id, s.images, 'poster')} title={s.title}
        subtitle={[s.year, s.network].filter(Boolean).join(' · ')} badge={s.monitored ? null : ['Unmonitored', 'warn']}
        have={s.statistics?.episode_file_count} total={s.statistics?.episode_count} corner={seasonCount(s)} />
    {/each}
  </div>
  </Scrubber>
  {#if !shown.length}<p class="muted">No shows match.</p>{/if}
{/if}
