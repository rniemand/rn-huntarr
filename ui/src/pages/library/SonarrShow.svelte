<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { onDestroy } from 'svelte';
  import { api, post, put, message } from '../../lib/api';
  import { BatchSearch } from '../../lib/batchSearch.svelte';
  import { Picker } from '../../lib/pick.svelte';
  import { pickPage } from '../../lib/pick';
  import { toast } from '../../lib/toast.svelte';
  import { Cached } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { Downloads } from '../../lib/downloads.svelte';
  import { encoding, toastQueued } from '../../lib/encoding.svelte';
  import { searchNote, type SearchAnswer } from '../../lib/history';
  import { bySeason, cover, gb, neighbours, savedGallerySort, sortGallery, toggleFavorite, type ArrImage, showStatus } from '../../lib/library';
  import { loadContinue, type Next } from '../../lib/watch';
  import { navigate } from '../../lib/router.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Modal from '../../components/Modal.svelte';
  import * as icons from '../../lib/icons';
  import TitleSwitcher, { type Choice } from '../../components/TitleSwitcher.svelte';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import Overview from '../../components/Overview.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import QualityProfile from '../../components/QualityProfile.svelte';
  import { favoritesOnly, filters, keep, missingOnly, sorts, statuses } from './SonarrShows.svelte';
  import Count from '../../components/Count.svelte';
  import { formatCount } from '../../lib/count';

  // LIB-02: one show: its poster and details, then its seasons as a gallery.
  interface Stats { episode_file_count: number; episode_count: number; total_episode_count: number; size_on_disk?: number }
  interface Season { season_number: number; monitored: boolean; statistics: Stats | null; images: ArrImage[] | null }
  interface Series {
    id: number; title: string; year: number; status: string | null; network: string | null; monitored: boolean;
    overview: string | null; seasons: Season[] | null; statistics: Stats | null; images: ArrImage[] | null; link: string | null;
    quality_profile_id: number; // LIB-61
    favorite: boolean; // LIB-103
  }

  let { id, seriesId }: { id: string; seriesId: string } = $props();
  let series = $state<Series | null>(null);
  let error = $state('');

  $effect(() => {
    data.load().catch((e) => (error = message(e)));
  });
  // CACHE-02: painted from RnHuntarr's cache, then from Sonarr when that was stale.
  const data = new Cached<Series>(() => `/api/instances/${id}/series/${seriesId}`, (s) => (series = s));
  const downloads = new Downloads('sonarr', () => id, (d) => d.media_id === Number(seriesId), () => data.load(true)); // LIB-91
  const seasons = $derived(bySeason(series?.seasons));

  let goOn = $state<Next | null>(null); // WATCH-08
  $effect(() => {
    loadContinue(id, seriesId).then((n) => (goOn = n)).catch(() => {}); // only its button depends on it
  });

  // LIB-64: the library's shows, to switch to another from the breadcrumb.
  type Listed = Pick<Series, 'id' | 'title' | 'year' | 'status' | 'monitored' | 'statistics' | 'images' | 'favorite'>;
  let listed = $state.raw<Listed[] | null>(null);
  const library = new Cached<Listed[]>(() => `/api/instances/${id}/series`, (all) => (listed = all));
  $effect(() => {
    library.load().catch(() => {}); // only the switcher (which asks again) and the buttons depend on it
  });
  const shows = $derived<Choice[] | null>(listed && listed.map((s) => ({ id: s.id, title: s.title, year: s.year, image: cover(id, s.images, 'poster'), href: `/sonarr/${id}/${s.id}` })));
  // LIB-83: Prev and Next, through the library gallery's shows in its order, keeping its filters and the show-unmonitored choice.
  const around = $derived.by(() => {
    const shown = sortGallery(visible(listed ?? []).filter((s) => keep(s, filters[id], missingOnly[id], statuses[id], favoritesOnly[id]) || String(s.id) === seriesId), sorts[savedGallerySort('sonarr', sorts)]?.[1], (s) => s.title);
    return neighbours(shown, seriesId, 'show', (s) => s.title, (s) => `/sonarr/${id}/${s.id}`);
  });

  // LIB-61
  let profileOpen = $state(false);
  let profileName = $state('');

  const whatGoes = $derived.by(() => {
    const st = series?.statistics;
    if (!st) return "The show's folder and every file in it";
    return `${formatCount(st.episode_file_count)} episode files${st.size_on_disk ? ` (${gb(st.size_on_disk)})` : ''} and the show's folder`;
  });

  const nameOf = (s: Season) => (s.season_number === 0 ? 'Specials' : `Season ${s.season_number}`);
  const seasonUrl = (s: Season) => `/api/instances/${id}/series/${seriesId}/seasons/${s.season_number}`;

  // LIB-99: search for a monitored season from its tile.
  let searchingSeason = $state<number | null>(null);
  async function searchSeason(s: Season) {
    searchingSeason = s.season_number;
    try {
      toast(searchNote(`${series?.title} ${nameOf(s)}`, await post<SearchAnswer>(`${seasonUrl(s)}/search`)));
    } catch (err) {
      toast(message(err), false);
    } finally {
      searchingSeason = null;
    }
  }

  // LIB-99: ticked seasons, as LIB-85's albums: what was searched or encoded is unticked, so what fails stays.
  const picker = new Picker();
  const batch = new BatchSearch();
  onDestroy(batch.stop); // leaving the page
  let doing = $state('');
  const shown = $derived(visible(seasons));
  const picked = $derived(shown.filter((s) => picker.ids.has(s.season_number)));
  const toSearch = $derived(picked.filter((s) => s.monitored));
  const toEncode = $derived(picked.filter((s) => s.statistics?.episode_file_count));
  const untick = (s: Season) => (picker.ids = new Set([...picker.ids].filter((k) => k !== s.season_number)));
  async function runPicked(what: string, rows: Season[], did: string, act: (s: Season) => Promise<unknown>) {
    doing = what;
    await batch.run(rows, act, (n) => `${formatCount(n)} season${n === 1 ? '' : 's'}`, did);
    await data.load().catch((err) => toast(message(err), false));
  }
  const searchPicked = () => runPicked('Searching', toSearch, 'searched', async (s) => {
    const r = await post<SearchAnswer>(`${seasonUrl(s)}/search`);
    untick(s);
    return r;
  });
  const encodePicked = () => runPicked('Queuing', toEncode, 'queued to encode', async (s) => {
    if (!(await post<{ queued: number }>(`${seasonUrl(s)}/encode`)).queued) throw new Error(`${nameOf(s)} is already encoded or queued.`);
    untick(s);
  });
  const monitorPicked = (monitored: boolean) => runPicked('Changing', picked.filter((s) => s.monitored !== monitored), monitored ? 'monitored' : 'unmonitored',
    (s) => put(`${seasonUrl(s)}/monitored`, { monitored }));

  // VENC-02: encode every downloaded episode of a season, from its tile.
  let encodingSeason = $state<number | null>(null);
  async function encodeSeason(s: Season) {
    const what = nameOf(s);
    encodingSeason = s.season_number;
    try {
      const r = await post<{ queued: number }>(`${seasonUrl(s)}/encode`);
      toastQueued(r.queued, `Queued ${formatCount(r.queued)} ${r.queued === 1 ? 'episode' : 'episodes'} from ${what} to encode.`, `Nothing to encode in ${what}: already encoded or queued.`);
    } catch (err) {
      toast(message(err), false);
    } finally {
      encodingSeason = null;
    }
  }
  // VENC-02: every downloaded episode of the show, all seasons.
  let encodingShow = $state(false);
  async function encodeShow() {
    encodingShow = true;
    try {
      const r = await post<{ queued: number }>(`/api/instances/${id}/series/${seriesId}/encode`);
      toastQueued(r.queued, `Queued ${formatCount(r.queued)} ${r.queued === 1 ? 'episode' : 'episodes'} of ${series?.title} to encode.`, `Nothing to encode in ${series?.title}: already encoded or queued.`);
    } catch (err) {
      toast(message(err), false);
    } finally {
      encodingShow = false;
    }
  }

  // LIB-76: one search for everything the show is missing. A long one outlasts the request's 3 minutes and goes on in Sonarr.
  let searching = $state(false);
  async function searchMissing() {
    const title = series?.title;
    searching = true;
    try {
      toast(searchNote(title ?? 'the show', await post<SearchAnswer>(`/api/instances/${id}/series/${seriesId}/search-missing`)));
    } catch (err) {
      toast(message(err), false);
    } finally {
      searching = false;
    }
  }

  // LIB-27: remove the show from Sonarr and delete its files from disk, after a confirmation; then back to the library.
  let deleting = $state(false);
  let deleteError = $state('');
  let busy = $state(false);

  async function confirmDelete(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    try {
      await api('DELETE', `/api/instances/${id}/series/${seriesId}`);
      toast(`Deleted ${series?.title ?? 'the show'} and its files.`);
      navigate(`/sonarr/${id}`);
    } catch (err) {
      if (deleting) deleteError = message(err);
      else toast(message(err), false);
      busy = false;
    }
  }
</script>

{#if error}
  <LoadError text={error} title={series?.title ?? 'Show'} crumbs={[['Sonarr library', `/sonarr/${id}`]]} />
{:else if series === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {@const poster = cover(id, series.images, 'poster')}
  <CacheNotice meta={data.meta} app="Sonarr" />
  <LibraryHead crumbs={[['Sonarr library', `/sonarr/${id}`]]} title={series.title} src={poster} link={['Sonarr', series.link]} prev={around.prev} next={around.next}
    reload={{ run: () => data.load(true).catch((e) => toast(message(e), false)), busy: data.reloading }}>
    <div class="facts">
      <span class="muted">{[series.year, series.network].filter(Boolean).join(' · ')}</span>
      {#if series.status}<span class="badge {showStatus(series.status)[1]}">{showStatus(series.status)[0]}</span>{/if}
    </div>
    <dl class="summary">
      {#if series.statistics}
        {@const st = series.statistics}
        <div class={st.episode_file_count >= st.episode_count ? 'good' : 'warn'}><dt>Episodes</dt><dd><Count n={st.episode_file_count} /> / <Count n={st.episode_count} /></dd></div>
        <div><dt>Size</dt><dd>{gb(st.size_on_disk ?? 0)}</dd></div>
      {/if}
      <div class="upgrades"><dt>Quality profile</dt><dd>{profileName || '—'}</dd></div>
    </dl>
    {#if series.overview}<Overview text={series.overview} />{/if}
    {#snippet current()}
      {#if series}<TitleSwitcher title={series.title} current={series.id} choices={shows} load={() => library.load()} noun="show" />{/if}
    {/snippet}
    {#snippet actions()}
      {#if series}
        {#if goOn}<IconButton labelled sameTab icon={icons.play} tone="primary" text={`Continue ${goOn.code}`} label={`Continue ${series.title} with ${goOn.code}`} href={`/watch/sonarr/${id}/${goOn.item_id}`} />{/if}
        {#if series.statistics && series.statistics.episode_file_count < series.statistics.episode_count}
          <IconButton labelled icon={icons.search} tone={goOn ? '' : 'primary'} text="Search missing" label={`Search missing: the monitored episodes of ${series.title} that have aired and aren't downloaded`} busy={searching} onclick={searchMissing} />
        {/if}
        <MonitorToggle button bind:monitored={series.monitored} url={`/api/instances/${id}/series/${series.id}/monitored`} />
        <IconButton labelled icon={icons.sliders} text="Change quality" label={`Change quality profile of ${series.title}`} onclick={() => (profileOpen = true)} />
        <IconButton labelled icon={series.favorite ? icons.liked : icons.like} text={series.favorite ? 'Unfavourite' : 'Favourite'}
          label={series.favorite ? `Unfavourite ${series.title}` : `Favourite ${series.title}`} onclick={() => toggleFavorite(id, 'series', series!)} />
        {#if encoding.sonarr && series.statistics?.episode_file_count}
          <IconButton labelled icon={icons.encodeVideo} text="Encode show" label={`Encode show: every downloaded episode of ${series.title}`} busy={encodingShow} onclick={encodeShow} />
        {/if}
        <IconButton labelled icon={icons.trash} tone="danger" text="Delete show" label={`Delete show and files: ${series.title}`} onclick={() => { deleteError = ''; deleting = true; }} />
      {/if}
    {/snippet}
  </LibraryHead>
  <QualityProfile {id} app="Sonarr" noun="show" name={series.title} url={`/api/instances/${id}/series/${series.id}`} reload={() => data.load(true)}
    bind:open={profileOpen} bind:current={series.quality_profile_id} bind:label={profileName} />
  <div class="section-head"><h2>Seasons</h2>
    {#if shown.length || picker.on}<button type="button" class="link small select" disabled={!!batch.progress} onclick={() => picker.toggle()}>{picker.on ? 'Done' : 'Select'}</button>{/if}
    <UnmonitoredToggle /></div>
  {#if picker.on}
    <div class="bulk pick" role="toolbar" aria-label="Selected seasons">
      {#if batch.progress}
        <span class="spinner" aria-hidden="true"></span>
        <strong class="small" role="status">{doing} <Count n={batch.progress.at} /> of <Count n={batch.progress.of} />…</strong>
        <button type="button" class="small" onclick={batch.stop}>Stop after this one</button>
      {:else}
        <strong class="small" role="status"><Count n={picked.length} /> selected</strong>
        <button type="button" class="link small" disabled={!shown.length} onclick={() => (picker.ids = pickPage(picker.ids, shown.map((s) => s.season_number)))}>{shown.length && picked.length === shown.length ? 'Select none' : 'Select all'}</button>
        <IconButton labelled icon={icons.search} text="Search" label="Search for the selected seasons that are monitored, one after another" disabled={!toSearch.length} onclick={searchPicked} />
        {#if encoding.sonarr}
          <IconButton labelled icon={icons.encodeVideo} text="Encode" label="Encode every downloaded episode of the selected seasons" disabled={!toEncode.length} onclick={encodePicked} />
        {/if}
        <IconButton labelled icon={icons.monitored} text="Monitor" label="Monitor the selected seasons" disabled={picked.every((s) => s.monitored)} onclick={() => monitorPicked(true)} />
        <IconButton labelled icon={icons.unmonitored} text="Unmonitor" label="Stop monitoring the selected seasons" disabled={!picked.some((s) => s.monitored)} onclick={() => monitorPicked(false)} />
        <button type="button" class="link small" onclick={() => picker.toggle()}>Done</button>
      {/if}
    </div>
  {/if}
  <div class="gallery small-tiles">
    {#each shown as s (s.season_number)}
      {@const name = nameOf(s)}
      <div class="season">
        <PosterTile href={`/sonarr/${id}/${series.id}/${s.season_number}`} src={cover(id, s.images, 'poster') ?? poster}
          title={name}
          onpick={picker.on ? (e) => { if (!batch.progress) picker.pick(shown.map((x) => x.season_number), s.season_number, e.shiftKey); } : undefined} picked={picker.on && picker.ids.has(s.season_number)}
          subtitle={s.statistics ? `${formatCount(s.statistics.episode_file_count)} / ${formatCount(s.statistics.total_episode_count)} episodes` : ''}
          badge={downloads.tile((d) => d.part_id === s.season_number) ?? (s.monitored ? null : ['Unmonitored', 'warn'])} have={s.statistics?.episode_file_count} total={s.statistics?.episode_count} />
        <div class="season-actions">
          <!-- LIB-65 -->
          <MonitorToggle bind:monitored={s.monitored} url={`/api/instances/${id}/series/${series.id}/seasons/${s.season_number}/monitored`} item={name} />
          {#if s.monitored}
            <IconButton plain icon={icons.search} label={`Search for ${name}`} busy={searchingSeason === s.season_number} onclick={() => searchSeason(s)} />
          {/if}
          {#if encoding.sonarr && s.statistics?.episode_file_count}
            <IconButton labelled icon={icons.encodeVideo} text="Encode" label={`Encode every downloaded episode of ${name}`}
              busy={encodingSeason === s.season_number} onclick={() => encodeSeason(s)} />
          {/if}
        </div>
      </div>
    {/each}
  </div>
{/if}

<Modal bind:open={deleting} title="Delete show">
  <form onsubmit={confirmDelete}>
    <p>Delete <strong>{series?.title}</strong> from Sonarr, and its files from disk?</p>
    <p class="muted small">{whatGoes} will be deleted. This can't be undone.</p>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (deleting = false)}>Cancel</button>
      <button class="danger" disabled={busy}>Delete show and files</button>
    </div>
  </form>
</Modal>

<style>
  .pick { position: sticky; top: calc(var(--topbar-height, 0px) + var(--player-height, 0px) + 0.25rem); z-index: 6; } /* in view while the gallery scrolls */
  .select { margin-right: auto; }
  .season { display: flex; flex-direction: column; gap: 0.4rem; min-width: 0; }
  .season-actions { display: flex; align-items: center; flex-wrap: wrap; gap: 0.4rem; }
</style>
