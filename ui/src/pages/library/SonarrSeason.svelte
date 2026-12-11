<script lang="ts">
  import { api, get, post, message } from '../../lib/api';
  import { bySeason, cover, date, gb, type ArrImage, type Tone } from '../../lib/library';
  import * as icons from '../../lib/icons';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Modal from '../../components/Modal.svelte';
  import { tip } from '../../lib/tooltip';

  // LIB-02: one season: its episodes with aired date and status. LIB-11: per episode, monitor, search, and delete its file. LIB-14: the file's quality and size. LIB-17: an interactive search, picking the release to grab.
  interface Season { season_number: number; monitored: boolean; images: ArrImage[] | null }
  interface Series { id: number; title: string; seasons: Season[] | null; images: ArrImage[] | null; link: string | null }
  interface Episode { id: number; season_number: number; episode_number: number; title: string | null; air_date_utc: string | null; has_file: boolean; monitored: boolean; quality: string | null; size: number | null }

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

  interface Release {
    guid: string; indexer_id: number; indexer: string | null; title: string | null; size: number; age_hours: number;
    quality: string | null; protocol: string | null; seeders: number | null; leechers: number | null; approved: boolean;
    rejections: string[]; custom_format_score: number;
  }
  let picking = $state<Episode | null>(null);
  let releases = $state<Release[] | null>(null);
  let releaseError = $state('');
  let grabbing = $state<string | null>(null);

  async function interactive(e: Episode) {
    picking = e;
    releases = null;
    releaseError = '';
    try {
      const found = await get<Release[]>(`/api/instances/${id}/episodes/${e.id}/releases`);
      if (picking === e) releases = found; // ignore a search the user has since closed or replaced
    } catch (err) {
      if (picking === e) releaseError = message(err);
    }
  }

  async function grab(r: Release) {
    if (!picking) return;
    grabbing = r.guid;
    releaseError = '';
    try {
      await post(`/api/instances/${id}/releases`, { guid: r.guid, indexer_id: r.indexer_id });
      note = { ok: true, text: `Sent ${r.title ?? 'the release'} to the download client for ${code(picking)}.` };
      picking = null;
    } catch (err) {
      releaseError = message(err);
    } finally {
      grabbing = null;
    }
  }

  const age = (hours: number) => (hours < 24 ? `${Math.max(1, Math.round(hours))} h` : `${Math.round(hours / 24)} d`);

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
  {@const others = bySeason(series.seasons)}
  {#if others.length > 1}
    <!-- LIB-15: jump straight to another season of the show -->
    <nav class="season-nav small" aria-label="Seasons">
      {#each others as s (s.season_number)}
        <a href={`/sonarr/${id}/${series.id}/${s.season_number}`} class:current={s.season_number === Number(season)}
          aria-current={s.season_number === Number(season) ? 'page' : undefined}>{s.season_number === 0 ? 'Specials' : `Season ${s.season_number}`}</a>
      {/each}
    </nav>
  {/if}
  {#if note}<p class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</p>{/if}
  <div class="card">
    <table>
      <thead><tr><th>#</th><th>Title</th><th>Aired</th><th>Status</th><th>File</th><th></th></tr></thead>
      <tbody>
        {#each episodes as e (e.id)}
          {@const [label, tone] = episodeState(e)}
          <tr>
            <td>{e.episode_number}</td>
            <td>{e.title ?? ''}</td>
            <td class="muted">{date(e.air_date_utc)}</td>
            <td><span class="badge {tone}">{label}</span></td>
            <td class="muted small">{e.has_file ? `${e.quality ?? 'Unknown quality'} · ${gb(e.size ?? 0)}` : ''}</td>
            <td>
              <div class="icon-row tight">
                <MonitorToggle bind:monitored={e.monitored} url={`/api/instances/${id}/episodes/${e.id}/monitored`} item={code(e)} />
                <IconButton plain icon={icons.search} label={`Search for ${code(e)}`} onclick={() => search(e)} />
                <IconButton plain icon={icons.releases} label={`Interactive search for ${code(e)}: pick the release`} onclick={() => interactive(e)} />
                <IconButton plain icon={icons.trash} label={`Delete the file for ${code(e)}`} tone="danger" disabled={!e.has_file}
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

<Modal wide bind:open={() => picking !== null, (v) => { if (!v) picking = null; }}
  title={`Releases for ${series?.title ?? ''} ${picking ? code(picking) : ''}`}>
  {#if releaseError}<p class="error small" role="alert">{releaseError}</p>{/if}
  {#if releases === null}
    {#if !releaseError}<p class="muted" role="status">Searching Sonarr's indexers… this can take a minute.</p>{/if}
  {:else if releases.length === 0}
    <p class="muted">No releases found.</p>
  {:else}
    <div class="releases">
      <table class="small">
        <thead><tr><th>Release</th><th>Indexer</th><th>Quality</th><th>Size</th><th>Age</th><th>Peers</th><th>Score</th><th></th></tr></thead>
        <tbody>
          {#each releases as r (r.indexer_id + r.guid)}
            <tr>
              <td class="title">
                {r.title ?? ''}
                {#if !r.approved}<span class="badge bad" use:tip={r.rejections.join('; ') || 'Rejected by Sonarr'}>Rejected</span>{/if}
              </td>
              <td class="muted">{r.indexer ?? ''}</td>
              <td>{r.quality ?? ''}</td>
              <td class="muted">{gb(r.size)}</td>
              <td class="muted">{age(r.age_hours)}</td>
              <td class="muted">{r.protocol === 'torrent' ? `${r.seeders ?? 0} / ${r.leechers ?? 0}` : ''}</td>
              <td class="muted">{r.custom_format_score}</td>
              <td>
                <IconButton plain icon={icons.download} disabled={grabbing !== null}
                  label={r.approved ? `Download ${r.title ?? 'this release'}` : `Download anyway (Sonarr rejected it: ${r.rejections.join('; ')})`}
                  onclick={() => grab(r)} />
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  {/if}
  <p class="muted small">In Sonarr's order: best first. Rejected releases can still be downloaded.</p>
</Modal>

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

<style>
  .releases { max-height: 60vh; overflow: auto; }
  .releases .title { word-break: break-all; }
  .releases .badge { margin-left: 0.35rem; }
  .season-nav { display: flex; flex-wrap: wrap; gap: 0.4rem; margin-bottom: 1rem; }
  .season-nav a { padding: 0.15rem 0.6rem; border: 1px solid var(--border); border-radius: 999px; color: var(--text); text-decoration: none; }
  .season-nav a:hover { border-color: var(--accent); color: var(--accent); }
  .season-nav a.current { background: var(--accent); border-color: var(--accent); color: var(--accent-text); }
</style>
