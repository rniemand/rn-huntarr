<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { api, post, message } from '../../lib/api';
  import { Cached } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { encoding } from '../../lib/encoding.svelte';
  import { bySeason, cover, gb, type ArrImage } from '../../lib/library';
  import { navigate } from '../../lib/router.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Modal from '../../components/Modal.svelte';
  import * as icons from '../../lib/icons';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';

  // LIB-02: one show: its poster and details, then its seasons as a gallery.
  interface Stats { episode_file_count: number; episode_count: number; total_episode_count: number; size_on_disk?: number }
  interface Season { season_number: number; monitored: boolean; statistics: Stats | null; images: ArrImage[] | null }
  interface Series {
    id: number; title: string; year: number; status: string | null; network: string | null; monitored: boolean;
    overview: string | null; seasons: Season[] | null; statistics: Stats | null; images: ArrImage[] | null; link: string | null;
  }

  let { id, seriesId }: { id: string; seriesId: string } = $props();
  let series = $state<Series | null>(null);
  let error = $state('');

  $effect(() => {
    data.load().catch((e) => (error = message(e)));
  });
  // CACHE-02: painted from RnHuntarr's cache, then from Sonarr when that was stale.
  const data = new Cached<Series>(() => `/api/instances/${id}/series/${seriesId}`, (s) => (series = s));
  const seasons = $derived(bySeason(series?.seasons));

  const whatGoes = $derived.by(() => {
    const st = series?.statistics;
    if (!st) return "The show's folder and every file in it";
    return `${st.episode_file_count} episode files${st.size_on_disk ? ` (${gb(st.size_on_disk)})` : ''} and the show's folder`;
  });

  // VENC-02: encode every downloaded episode of a season, from its tile.
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let encodingSeason = $state<number | null>(null);
  async function encodeSeason(s: Season) {
    const what = s.season_number === 0 ? 'Specials' : `Season ${s.season_number}`;
    encodingSeason = s.season_number;
    try {
      const r = await post<{ queued: number }>(`/api/instances/${id}/series/${seriesId}/seasons/${s.season_number}/encode`);
      note = { ok: true, text: r.queued ? `Queued ${r.queued} ${r.queued === 1 ? 'episode' : 'episodes'} from ${what} to encode.` : `Nothing to encode in ${what}: already encoded or queued.` };
    } catch (err) {
      note = { ok: false, text: message(err) };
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
      note = { ok: true, text: r.queued ? `Queued ${r.queued} ${r.queued === 1 ? 'episode' : 'episodes'} of ${series?.title} to encode.` : `Nothing to encode in ${series?.title}: already encoded or queued.` };
    } catch (err) {
      note = { ok: false, text: message(err) };
    } finally {
      encodingShow = false;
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
      navigate(`/sonarr/${id}`);
    } catch (err) {
      deleteError = message(err);
      busy = false;
    }
  }
</script>

{#if error}
  <LoadError text={error} />
{:else if series === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {@const poster = cover(id, series.images, 'poster')}
  <CacheNotice meta={data.meta} app="Sonarr" />
  <LibraryHead crumbs={[['Sonarr library', `/sonarr/${id}`]]} title={series.title} src={poster} link={['Sonarr', series.link]}
    reload={{ run: () => data.load(true).catch((e) => (note = { ok: false, text: message(e) })), busy: data.reloading }}>
    <div class="facts">
      <span class="muted">{[series.year, series.network].filter(Boolean).join(' · ')}</span>
      {#if series.status}<span class="badge muted">{series.status}</span>{/if}
      <MonitorToggle bind:monitored={series.monitored} url={`/api/instances/${id}/series/${series.id}/monitored`} />
      {#if series.statistics}<span class="muted small">{series.statistics.episode_file_count} / {series.statistics.episode_count} episodes downloaded</span>{/if}
      {#if encoding.sonarr && series.statistics?.episode_file_count}
        <IconButton icon={icons.encodeVideo} text="Encode show" label={`Encode every downloaded episode of ${series.title}`} busy={encodingShow} onclick={encodeShow} />
      {/if}
      <IconButton icon={icons.trash} tone="danger" text="Delete" label="Delete this show and its files" onclick={() => { deleteError = ''; deleting = true; }} />
    </div>
    {#if series.overview}<p class="overview">{series.overview}</p>{/if}
  </LibraryHead>
  <div class="section-head"><h2>Seasons</h2><UnmonitoredToggle /></div>
  {#if note}<p class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</p>{/if}
  <div class="gallery small-tiles">
    {#each visible(seasons) as s (s.season_number)}
      {@const name = s.season_number === 0 ? 'Specials' : `Season ${s.season_number}`}
      <div class="season">
        <PosterTile href={`/sonarr/${id}/${series.id}/${s.season_number}`} src={cover(id, s.images, 'poster') ?? poster}
          title={name}
          subtitle={s.statistics ? `${s.statistics.episode_file_count} / ${s.statistics.total_episode_count} episodes` : ''}
          badge={s.monitored ? null : ['Unmonitored', 'warn']} have={s.statistics?.episode_file_count} total={s.statistics?.episode_count} />
        {#if encoding.sonarr && s.statistics?.episode_file_count}
          <div class="icon-row tight">
            <IconButton plain icon={icons.encodeVideo} text="Encode" label={`Encode every downloaded episode of ${name}`}
              busy={encodingSeason === s.season_number} onclick={() => encodeSeason(s)} />
          </div>
        {/if}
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
  .season { display: flex; flex-direction: column; gap: 0.2rem; min-width: 0; }
</style>
