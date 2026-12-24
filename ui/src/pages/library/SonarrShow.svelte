<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { api, post, message } from '../../lib/api';
  import { toast } from '../../lib/toast.svelte';
  import { Cached } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { Downloads } from '../../lib/downloads.svelte';
  import { encoding, toastQueued } from '../../lib/encoding.svelte';
  import { searchNote, type SearchAnswer } from '../../lib/history';
  import { bySeason, cover, gb, neighbours, savedGallerySort, sortGallery, type ArrImage, showStatus } from '../../lib/library';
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
  import { filters, keep, missingOnly, sorts, statuses } from './SonarrShows.svelte';
  import Count from '../../components/Count.svelte';
  import { formatCount } from '../../lib/count';

  // LIB-02: one show: its poster and details, then its seasons as a gallery.
  interface Stats { episode_file_count: number; episode_count: number; total_episode_count: number; size_on_disk?: number }
  interface Season { season_number: number; monitored: boolean; statistics: Stats | null; images: ArrImage[] | null }
  interface Series {
    id: number; title: string; year: number; status: string | null; network: string | null; monitored: boolean;
    overview: string | null; seasons: Season[] | null; statistics: Stats | null; images: ArrImage[] | null; link: string | null;
    quality_profile_id: number; // LIB-61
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
  type Listed = Pick<Series, 'id' | 'title' | 'year' | 'status' | 'monitored' | 'statistics' | 'images'>;
  let listed = $state.raw<Listed[] | null>(null);
  const library = new Cached<Listed[]>(() => `/api/instances/${id}/series`, (all) => (listed = all));
  $effect(() => {
    library.load().catch(() => {}); // only the switcher (which asks again) and the buttons depend on it
  });
  const shows = $derived<Choice[] | null>(listed && listed.map((s) => ({ id: s.id, title: s.title, year: s.year, image: cover(id, s.images, 'poster'), href: `/sonarr/${id}/${s.id}` })));
  // LIB-83: Prev and Next, through the library gallery's shows in its order, keeping its filters and the show-unmonitored choice.
  const around = $derived.by(() => {
    const shown = sortGallery(visible(listed ?? []).filter((s) => keep(s, filters[id], missingOnly[id], statuses[id]) || String(s.id) === seriesId), sorts[savedGallerySort('sonarr', sorts)]?.[1], (s) => s.title);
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

  // VENC-02: encode every downloaded episode of a season, from its tile.
  let encodingSeason = $state<number | null>(null);
  async function encodeSeason(s: Season) {
    const what = s.season_number === 0 ? 'Specials' : `Season ${s.season_number}`;
    encodingSeason = s.season_number;
    try {
      const r = await post<{ queued: number }>(`/api/instances/${id}/series/${seriesId}/seasons/${s.season_number}/encode`);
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
        {#if encoding.sonarr && series.statistics?.episode_file_count}
          <IconButton labelled icon={icons.encodeVideo} text="Encode show" label={`Encode show: every downloaded episode of ${series.title}`} busy={encodingShow} onclick={encodeShow} />
        {/if}
        <IconButton labelled icon={icons.trash} tone="danger" text="Delete show" label={`Delete show and files: ${series.title}`} onclick={() => { deleteError = ''; deleting = true; }} />
      {/if}
    {/snippet}
  </LibraryHead>
  <QualityProfile {id} app="Sonarr" noun="show" name={series.title} url={`/api/instances/${id}/series/${series.id}`} reload={() => data.load(true)}
    bind:open={profileOpen} bind:current={series.quality_profile_id} bind:label={profileName} />
  <div class="section-head"><h2>Seasons</h2><UnmonitoredToggle /></div>
  <div class="gallery small-tiles">
    {#each visible(seasons) as s (s.season_number)}
      {@const name = s.season_number === 0 ? 'Specials' : `Season ${s.season_number}`}
      <div class="season">
        <PosterTile href={`/sonarr/${id}/${series.id}/${s.season_number}`} src={cover(id, s.images, 'poster') ?? poster}
          title={name}
          subtitle={s.statistics ? `${formatCount(s.statistics.episode_file_count)} / ${formatCount(s.statistics.total_episode_count)} episodes` : ''}
          badge={downloads.tile((d) => d.part_id === s.season_number) ?? (s.monitored ? null : ['Unmonitored', 'warn'])} have={s.statistics?.episode_file_count} total={s.statistics?.episode_count} />
        <div class="season-actions">
          <!-- LIB-65 -->
          <MonitorToggle bind:monitored={s.monitored} url={`/api/instances/${id}/series/${series.id}/seasons/${s.season_number}/monitored`} item={name} />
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
  .season { display: flex; flex-direction: column; gap: 0.4rem; min-width: 0; }
  .season-actions { display: flex; align-items: center; flex-wrap: wrap; gap: 0.4rem; }
</style>
