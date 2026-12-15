<script lang="ts">
  import { api, get, message } from '../../lib/api';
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
    get<Series>(`/api/instances/${id}/series/${seriesId}`).then((s) => (series = s)).catch((e) => (error = message(e)));
  });
  const seasons = $derived(bySeason(series?.seasons));

  const whatGoes = $derived.by(() => {
    const st = series?.statistics;
    if (!st) return "The show's folder and every file in it";
    return `${st.episode_file_count} episode files${st.size_on_disk ? ` (${gb(st.size_on_disk)})` : ''} and the show's folder`;
  });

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
  <p class="error">{error}</p>
{:else if series === null}
  <p class="muted">Loading…</p>
{:else}
  {@const poster = cover(id, series.images, 'poster')}
  <LibraryHead crumbs={[['Sonarr library', `/sonarr/${id}`]]} title={series.title} src={poster} link={['Sonarr', series.link]}>
    <div class="facts">
      <span class="muted">{[series.year, series.network].filter(Boolean).join(' · ')}</span>
      {#if series.status}<span class="badge muted">{series.status}</span>{/if}
      <MonitorToggle bind:monitored={series.monitored} url={`/api/instances/${id}/series/${series.id}/monitored`} />
      {#if series.statistics}<span class="muted small">{series.statistics.episode_file_count} / {series.statistics.episode_count} episodes downloaded</span>{/if}
      <IconButton icon={icons.trash} tone="danger" text="Delete" label="Delete this show and its files" onclick={() => { deleteError = ''; deleting = true; }} />
    </div>
    {#if series.overview}<p class="overview">{series.overview}</p>{/if}
  </LibraryHead>
  <div class="section-head"><h2>Seasons</h2><UnmonitoredToggle /></div>
  <div class="gallery small-tiles">
    {#each visible(seasons) as s (s.season_number)}
      <PosterTile href={`/sonarr/${id}/${series.id}/${s.season_number}`} src={cover(id, s.images, 'poster') ?? poster}
        title={s.season_number === 0 ? 'Specials' : `Season ${s.season_number}`}
        subtitle={s.statistics ? `${s.statistics.episode_file_count} / ${s.statistics.total_episode_count} episodes` : ''}
        badge={s.monitored ? null : ['Unmonitored', 'warn']} have={s.statistics?.episode_file_count} total={s.statistics?.episode_count} />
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
