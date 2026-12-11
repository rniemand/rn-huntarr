<script lang="ts">
  import { api, get, post, message } from '../../lib/api';
  import { cover, date, type ArrImage, type Tone } from '../../lib/library';
  import * as icons from '../../lib/icons';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Modal from '../../components/Modal.svelte';

  // LIB-02: one season: its episodes with aired date and status. LIB-11: per episode, monitor, search, and delete its file.
  interface Season { season_number: number; monitored: boolean; images: ArrImage[] | null }
  interface Series { id: number; title: string; seasons: Season[] | null; images: ArrImage[] | null; link: string | null }
  interface Episode { id: number; season_number: number; episode_number: number; title: string | null; air_date_utc: string | null; has_file: boolean; monitored: boolean }

  let { id, seriesId, season }: { id: string; seriesId: string; season: string } = $props();
  let series = $state<Series | null>(null);
  let episodes = $state<Episode[] | null>(null);
  let error = $state('');
  let note = $state<{ ok: boolean; text: string } | null>(null);

  const loadEpisodes = () =>
    get<Episode[]>(`/api/instances/${id}/series/${seriesId}/episodes`).then((e) => (episodes = e.filter((x) => x.season_number === Number(season))));

  $effect(() => {
    Promise.all([get<Series>(`/api/instances/${id}/series/${seriesId}`).then((s) => (series = s)), loadEpisodes()]).catch((e) => (error = message(e)));
  });

  function episodeState(e: Episode): [string, Tone] {
    if (e.has_file) return ['Downloaded', 'good'];
    if (!e.monitored) return ['Unmonitored', 'muted'];
    if (!e.air_date_utc || new Date(e.air_date_utc) > new Date()) return ['Unaired', 'muted'];
    return ['Missing', 'bad'];
  }
  const title = $derived(season === '0' ? 'Specials' : `Season ${season}`);
  const code = (e: Episode) => `S${String(e.season_number).padStart(2, '0')}E${String(e.episode_number).padStart(2, '0')}`;

  async function search(e: Episode) {
    try {
      await post(`/api/instances/${id}/episodes/${e.id}/search`);
      note = { ok: true, text: `Search started for ${code(e)}.` };
    } catch (err) {
      note = { ok: false, text: message(err) };
    }
  }

  let deleting = $state<Episode | null>(null);
  let deleteError = $state('');
  let busy = $state(false);

  async function confirmDelete(event: SubmitEvent) {
    event.preventDefault();
    if (!deleting) return;
    busy = true;
    try {
      await api('DELETE', `/api/instances/${id}/episodes/${deleting.id}/file`);
      note = { ok: true, text: `Deleted the file for ${code(deleting)}.` };
      deleting = null;
      await loadEpisodes(); // Sonarr may also unmonitor it, depending on its settings
    } catch (err) {
      deleteError = message(err);
    } finally {
      busy = false;
    }
  }
</script>

{#if error}
  <p class="error">{error}</p>
{:else if series === null || episodes === null}
  <p class="muted">Loading…</p>
{:else}
  {@const current = series.seasons?.find((s) => s.season_number === Number(season))}
  {@const art = cover(id, current?.images, 'poster') ?? cover(id, series.images, 'poster')}
  <LibraryHead crumbs={[['Sonarr library', `/sonarr/${id}`], [series.title, `/sonarr/${id}/${series.id}`]]} {title} src={art} link={['Sonarr', series.link]}>
    <div class="facts">
      <span class="muted">{episodes.filter((e) => e.has_file).length} / {episodes.length} episodes downloaded</span>
      {#if current}<MonitorToggle bind:monitored={current.monitored} url={`/api/instances/${id}/series/${series.id}/seasons/${season}/monitored`} />{/if}
    </div>
  </LibraryHead>
  {#if note}<p class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</p>{/if}
  <div class="card">
    <table>
      <thead><tr><th>#</th><th>Title</th><th>Aired</th><th>Status</th><th>Monitored</th><th></th></tr></thead>
      <tbody>
        {#each episodes as e (e.id)}
          {@const [label, tone] = episodeState(e)}
          <tr>
            <td>{e.episode_number}</td>
            <td>{e.title ?? ''}</td>
            <td class="muted">{date(e.air_date_utc)}</td>
            <td><span class="badge {tone}">{label}</span></td>
            <td><MonitorToggle bind:monitored={e.monitored} url={`/api/instances/${id}/episodes/${e.id}/monitored`} label={`Monitor ${code(e)}`} /></td>
            <td>
              <div class="icon-row">
                <IconButton icon={icons.search} label={`Search for ${code(e)}`} onclick={() => search(e)} />
                <IconButton icon={icons.trash} label={`Delete the file for ${code(e)}`} tone="danger" disabled={!e.has_file}
                  onclick={() => { deleteError = ''; deleting = e; }} />
              </div>
            </td>
          </tr>
        {:else}
          <tr><td colspan="6" class="muted">No episodes.</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}

<Modal bind:open={() => deleting !== null, (v) => { if (!v) deleting = null; }} title="Delete episode file">
  <form onsubmit={confirmDelete}>
    <p>Delete the file for <strong>{series?.title} {deleting ? code(deleting) : ''}{deleting?.title ? ` – ${deleting.title}` : ''}</strong>?</p>
    <p class="muted small">Sonarr deletes the file from disk (or moves it to its recycle bin, if one is set). The episode stays in Sonarr. This cannot be undone here.</p>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (deleting = null)}>Cancel</button>
      <button class="danger" disabled={busy}>Delete</button>
    </div>
  </form>
</Modal>
