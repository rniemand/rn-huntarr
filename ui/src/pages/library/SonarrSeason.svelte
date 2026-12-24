<script lang="ts">
  import { onDestroy } from 'svelte';
  import LoadError from '../../components/LoadError.svelte';
  import { api, post, put, message } from '../../lib/api';
  import { toast } from '../../lib/toast.svelte';
  import { Cached } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { bySeason, cover, date, episodeState, gb, type ArrImage } from '../../lib/library';
  import * as icons from '../../lib/icons';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Modal from '../../components/Modal.svelte';
  import ReleasePicker, { type ReleaseSearch } from '../../components/ReleasePicker.svelte';
  import MediaInfo from '../../components/MediaInfo.svelte';
  import WatchMark from '../../components/WatchMark.svelte';
  import { loadProgress, type Progress } from '../../lib/watch';
  import { Downloads } from '../../lib/downloads.svelte';
  import { encoding, toastQueued } from '../../lib/encoding.svelte';
  import { searchNote, type SearchAnswer } from '../../lib/history';
  import Count from '../../components/Count.svelte';
  import { formatCount } from '../../lib/count';
  import { poller } from '../../lib/poll';
  import { Picker } from '../../lib/pick.svelte';
  import { pickPage } from '../../lib/pick';
  import { BatchSearch } from '../../lib/batchSearch.svelte';

  // LIB-02: one season: its episodes with aired date and status. LIB-11: per episode, monitor, search, and delete its file. LIB-14: the file's quality and size. LIB-17: an interactive search, picking the release to grab.
  interface Season { season_number: number; monitored: boolean; images: ArrImage[] | null }
  interface Series { id: number; title: string; seasons: Season[] | null; images: ArrImage[] | null; link: string | null }
  interface Episode { id: number; season_number: number; episode_number: number; title: string | null; air_date_utc: string | null; has_file: boolean; monitored: boolean; quality: string | null; size: number | null;
    episode_file_id: number; encoded: boolean; encoding: 'queued' | 'running' | 'held' | null } // VENC-05

  let { id, seriesId, season }: { id: string; seriesId: string; season: string } = $props();
  let series = $state<Series | null>(null);
  let episodes = $state<Episode[] | null>(null);
  let error = $state('');

  // CACHE-02: painted from RnHuntarr's cache, then from Sonarr when that was stale. After an action the server has
  // invalidated the show's episodes, so loadEpisodes() is live (CACHE-04).
  const show = new Cached<Series>(() => `/api/instances/${id}/series/${seriesId}`, (s) => (series = s));
  const eps = new Cached<Episode[]>(() => `/api/instances/${id}/series/${seriesId}/episodes`,
    (e) => (episodes = e.filter((x) => x.season_number === Number(season))));
  const loadEpisodes = () => eps.load();
  const loadAll = (refresh = false) => Promise.all([show.load(refresh), eps.load(refresh)]);
  // Either read answering from an old copy says so.
  const meta = $derived(eps.meta?.state === 'offline' ? eps.meta : show.meta);

  $effect(() => {
    loadAll().catch((e) => (error = message(e)));
  });

  const downloads = new Downloads('sonarr', () => id, (d) => d.media_id === Number(seriesId) && d.part_id === Number(season), () => eps.load(true)); // LIB-87

  // VENC-23: while something is queued, so a finished copy shows up by itself
  const waiting = $derived(!!episodes?.some((e) => e.encoding));
  $effect(() => (waiting ? poller(loadEpisodes, 10_000).start() : undefined));

  let progress = $state<Record<number, Progress | undefined>>({}); // WATCH-08
  $effect(() => {
    loadProgress(id, seriesId).then((p) => (progress = p)).catch(() => {}); // only the marks depend on it
  });

  const title = $derived(season === '0' ? 'Specials' : `Season ${season}`);
  const code = (e: Episode) => `S${String(e.season_number).padStart(2, '0')}E${String(e.episode_number).padStart(2, '0')}`;

  let searching = $state<Record<number, boolean>>({});

  async function search(e: Episode) {
    searching[e.id] = true;
    try {
      toast(searchNote(code(e), await post<SearchAnswer>(`/api/instances/${id}/episodes/${e.id}/search`)));
    } catch (err) {
      toast(message(err), false);
    } finally {
      delete searching[e.id];
    }
  }

  // LIB-49: one search for the whole season, so Sonarr can take a season pack.
  let searchingSeason = $state(false);
  async function searchSeason() {
    const what = `${series?.title} ${title}`;
    searchingSeason = true;
    try {
      toast(searchNote(what, await post<SearchAnswer>(`/api/instances/${id}/series/${seriesId}/seasons/${season}/search`)));
      await loadEpisodes();
    } catch (err) {
      toast(message(err), false);
    } finally {
      searchingSeason = false;
    }
  }

  let picking = $state<ReleaseSearch | null>(null);

  // VENC-02: encode one episode or the whole season to the video folder; VENC-05/06: download either file, delete the encoded one.
  let encodingBusy = $state<Record<string, boolean>>({});
  async function encode(key: string, url: string, what: string) {
    encodingBusy[key] = true;
    try {
      const r = await post<{ queued: number }>(url);
      toastQueued(r.queued, `Queued ${formatCount(r.queued)} ${r.queued === 1 ? 'file' : 'files'} from ${what} to encode.`, `Nothing to encode in ${what}: already encoded or queued.`);
      await loadEpisodes();
    } catch (err) {
      toast(message(err), false);
    } finally {
      delete encodingBusy[key];
    }
  }
  let info = $state<string | null>(null); // LIB-79: the file whose media info is open
  const fileUrl = (e: Episode) => `/api/instances/${id}/videofiles/${e.episode_file_id}`;
  const encodeLabel: Record<string, string> = { queued: 'Queued to encode', running: 'Encoding', held: 'Encode held' };

  let removingEncoded = $state<Episode | null>(null);
  async function confirmRemoveEncoded(event: SubmitEvent) {
    event.preventDefault();
    if (!removingEncoded) return;
    const e = removingEncoded; // the dialog may be closed before the answer
    busy = true;
    try {
      await api('DELETE', `${fileUrl(e)}/encoded`);
      toast(`Deleted the encoded copy of ${code(e)}.`);
      if (removingEncoded === e) removingEncoded = null;
      await loadEpisodes();
    } catch (err) {
      if (removingEncoded) deleteError = message(err);
      else toast(message(err), false);
    } finally {
      busy = false;
    }
  }

  let deleting = $state<Episode | null>(null);
  let deleteError = $state('');
  let busy = $state(false);

  async function confirmDelete(event: SubmitEvent) {
    event.preventDefault();
    if (!deleting) return;
    const e = deleting; // as above
    busy = true;
    try {
      await api('DELETE', `/api/instances/${id}/episodes/${e.id}/file`);
      toast(`Deleted the file for ${code(e)}.`);
      if (deleting === e) deleting = null;
      await loadEpisodes(); // Sonarr may also unmonitor it, depending on its settings
    } catch (err) {
      if (deleting) deleteError = message(err);
      else toast(message(err), false);
    } finally {
      busy = false;
    }
  }

  // LIB-82: ticked episodes, searched for, encoded or their files deleted one after another; what fails stays ticked.
  const picker = new Picker();
  const batch = new BatchSearch();
  onDestroy(batch.stop); // leaving the page
  let doing = $state('');
  let deletingPicked = $state(false);
  const picked = $derived((episodes ?? []).filter((e) => picker.ids.has(e.id)));
  // one file can hold several episodes: it is encoded or deleted once
  const files = $derived([...new Map(picked.filter((e) => e.has_file).map((e) => [e.episode_file_id, e])).values()]);
  const toEncode = $derived(files.filter((e) => !e.encoded && !e.encoding));
  const alsoGone = $derived((episodes ?? []).filter((e) => e.has_file && !picker.ids.has(e.id) && files.some((f) => f.episode_file_id === e.episode_file_id)));
  const some = (noun: string) => (n: number) => `${formatCount(n)} ${noun}${n === 1 ? '' : 's'}`;
  const untick = (gone: (e: Episode) => boolean) => (picker.ids = new Set(picked.filter((e) => !gone(e)).map((e) => e.id)));
  async function runPicked(what: string, rows: Episode[], noun: string, did: string, act: (e: Episode) => Promise<unknown>) {
    doing = what;
    await batch.run(rows, act, some(noun), did);
    await loadEpisodes().catch((err) => toast(message(err), false));
  }
  const searchPicked = () => runPicked('Searching', picked, 'episode', 'searched', async (e) => {
    const r = await post<SearchAnswer>(`/api/instances/${id}/episodes/${e.id}/search`);
    untick((x) => x.id === e.id);
    return r;
  });
  const encodePicked = () => runPicked('Queuing', toEncode, 'file', 'queued to encode', async (e) => {
    if (!(await post<{ queued: number }>(`${fileUrl(e)}/encode`)).queued) throw new Error(`${code(e)} is already encoded or queued.`);
    untick((x) => x.episode_file_id === e.episode_file_id);
  });
  // LIB-100: they stay ticked, as on the artist page
  const monitorPicked = (monitored: boolean) => runPicked('Changing', picked.filter((e) => e.monitored !== monitored), 'episode', monitored ? 'monitored' : 'unmonitored',
    (e) => put(`/api/instances/${id}/episodes/${e.id}/monitored`, { monitored }));
  function deletePicked(event: SubmitEvent) {
    event.preventDefault();
    deletingPicked = false;
    return runPicked('Deleting', files, 'file', 'deleted', async (e) => {
      await api('DELETE', `/api/instances/${id}/episodes/${e.id}/file`);
      untick((x) => x.episode_file_id === e.episode_file_id);
    });
  }
</script>

{#if error}
  <LoadError text={error} title={title} crumbs={[['Sonarr library', `/sonarr/${id}`], [series?.title ?? 'Show', `/sonarr/${id}/${seriesId}`]]} />
{:else if series === null || episodes === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {@const current = series.seasons?.find((s) => s.season_number === Number(season))}
  {@const art = cover(id, current?.images, 'poster') ?? cover(id, series.images, 'poster')}
  <CacheNotice {meta} app="Sonarr" />
  <LibraryHead crumbs={[['Sonarr library', `/sonarr/${id}`], [series.title, `/sonarr/${id}/${series.id}`]]} {title} src={art} link={['Sonarr', series.link]}
    reload={{ run: () => loadAll(true).catch((e) => toast(message(e), false)), busy: show.reloading || eps.reloading }}>
    {@const have = episodes.filter((e) => e.has_file)}
    <dl class="summary">
      <div class={have.length >= episodes.length ? 'good' : 'warn'}><dt>Episodes</dt><dd><Count n={have.length} /> / <Count n={episodes.length} /></dd></div>
      <div><dt>Size</dt><dd>{gb(have.reduce((n, e) => n + (e.size ?? 0), 0))}</dd></div>
    </dl>
    {#snippet actions()}
      <IconButton labelled icon={icons.search} tone="primary" text="Search season" label={`Search season: the monitored episodes of ${title}`} busy={searchingSeason} onclick={searchSeason} />
      {#if current}<MonitorToggle button bind:monitored={current.monitored} url={`/api/instances/${id}/series/${seriesId}/seasons/${season}/monitored`} />{/if}
      {#if encoding.sonarr && episodes?.some((e) => e.has_file && !e.encoded && !e.encoding)}
        <IconButton labelled icon={icons.encodeVideo} text="Encode season" label={`Encode season: every downloaded episode of ${title}`} busy={encodingBusy.season}
          onclick={() => encode('season', `/api/instances/${id}/series/${seriesId}/seasons/${season}/encode`, title)} />
      {/if}
    {/snippet}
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
  {#if picked.length || batch.progress}
    <div class="bulk" role="toolbar" aria-label="Selected episodes">
      {#if batch.progress}
        <span class="spinner" aria-hidden="true"></span>
        <strong class="small" role="status">{doing} <Count n={batch.progress.at} /> of <Count n={batch.progress.of} />…</strong>
        <button type="button" class="small" onclick={batch.stop}>Stop after this one</button>
      {:else}
        <strong class="small" role="status"><Count n={picked.length} /> selected</strong>
        <IconButton labelled icon={icons.search} text="Search" label="Search for the selected episodes, one after another" onclick={searchPicked} />
        {#if encoding.sonarr && toEncode.length}
          <IconButton labelled icon={icons.encodeVideo} text="Encode" label="Encode the selected episodes that have no encoded copy yet" onclick={encodePicked} />
        {/if}
        <IconButton labelled icon={icons.monitored} text="Monitor" label="Monitor the selected episodes" disabled={picked.every((e) => e.monitored)} onclick={() => monitorPicked(true)} />
        <IconButton labelled icon={icons.unmonitored} text="Unmonitor" label="Stop monitoring the selected episodes" disabled={!picked.some((e) => e.monitored)} onclick={() => monitorPicked(false)} />
        {#if files.length}
          <IconButton labelled icon={icons.trash} tone="danger" text="Delete" label="Delete the files of the selected episodes" onclick={() => (deletingPicked = true)} />
        {/if}
        <button type="button" class="link small" onclick={() => picker.clear()}>Clear selection</button>
      {/if}
    </div>
  {/if}
  {@const order = episodes.map((e) => e.id)}
  <div class="card table-wrap">
    <table class="stack">
      <thead><tr><th class="tick"><input type="checkbox" checked={order.length > 0 && order.every((k) => picker.ids.has(k))} disabled={!!batch.progress}
        onclick={() => (picker.ids = pickPage(picker.ids, order))} aria-label="Select every episode of the season" /></th><th>#</th><th>Title</th><th>Aired</th><th>Status</th><th>File</th><th></th></tr></thead>
      <tbody>
        {#each episodes as e (e.id)}
          {@const [label, tone] = episodeState(e)}
          {@const download = downloads.badge((d) => d.episode_id === e.id)}
          <tr>
            <td class="tick"><input type="checkbox" checked={picker.ids.has(e.id)} disabled={!!batch.progress} onclick={(ev) => picker.pick(order, e.id, ev.shiftKey)} aria-label={`Select ${code(e)}`} /></td>
            <td class="lead">{e.episode_number}</td>
            <td class="primary">{e.title ?? ''} <WatchMark progress={progress[e.id]} /></td>
            <td class="muted">{date(e.air_date_utc)}</td>
            <td>{#if e.has_file || !download}<span class="badge {tone}">{label}</span>{/if}
              {#if download}<span class="badge {download.tone}" title={download.title || undefined}>{download.label}</span>{/if}</td>
            <td class="muted small">{e.has_file ? `${e.quality ?? 'Unknown quality'} · ${gb(e.size ?? 0)}` : ''}
              {#if e.encoded}<span class="copy"><span class="badge good">Encoded</span>
                <IconButton plain icon={icons.details} text="Media info of encoded" label={`Media info of the encoded copy of ${code(e)}`} onclick={() => (info = `${fileUrl(e)}/info?encoded=true`)} />
                <IconButton plain icon={icons.saveFile} text="Download encoded" label={`Download the encoded copy of ${code(e)}`} href={`${fileUrl(e)}/download?encoded=true`} />
                <IconButton plain icon={icons.trash} text="Delete encoded" label={`Delete the encoded copy of ${code(e)}`} tone="danger"
                  onclick={() => { deleteError = ''; removingEncoded = e; }} /></span>{:else if e.encoding}<span class="badge warn">{encodeLabel[e.encoding]}</span>{/if}</td>
            <td class="full">
              <div class="icon-row tight">
                <MonitorToggle bind:monitored={e.monitored} url={`/api/instances/${id}/episodes/${e.id}/monitored`} item={code(e)} />
                <IconButton plain icon={icons.search} text="Search" label={`Search for ${code(e)}`} busy={searching[e.id]} onclick={() => search(e)} />
                <IconButton plain icon={icons.releases} text="Pick release" label={`Interactive search for ${code(e)}: pick the release`} onclick={() => (picking = { url: `/api/instances/${id}/episodes/${e.id}/releases`, title: `${series?.title ?? ''} ${code(e)}`, what: code(e) })} />
                {#if e.has_file}
                  <span class="divide" aria-hidden="true"></span><!-- finding a file | the file itself -->
                  <IconButton plain sameTab icon={icons.play} text="Play" label={`Play ${code(e)}`} href={`/watch/sonarr/${id}/${e.id}`} />
                  <IconButton plain icon={icons.details} text="Media info" label={`Media info of the file for ${code(e)}`} onclick={() => (info = `${fileUrl(e)}/info`)} />
                  <IconButton plain icon={icons.saveFile} text="Download" label={`Download the file for ${code(e)}`} href={`${fileUrl(e)}/download`} />
                  {#if encoding.sonarr && !e.encoded && !e.encoding}
                    <IconButton plain icon={icons.encodeVideo} text="Encode" label={`Encode ${code(e)}`} busy={encodingBusy[e.id]}
                      onclick={() => encode(String(e.id), `${fileUrl(e)}/encode`, code(e))} />
                  {/if}
                  <IconButton plain icon={icons.trash} text="Delete" label={`Delete the file for ${code(e)}`} tone="danger"
                    onclick={() => { deleteError = ''; deleting = e; }} />
                {/if}
              </div>
            </td>
          </tr>
        {:else}
          <tr><td colspan="7" class="muted">No episodes.</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}

<MediaInfo bind:url={info} />
<ReleasePicker instanceId={id} app="Sonarr" bind:search={picking} ongrabbed={(text) => toast(text)} />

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

<Modal bind:open={deletingPicked} title="Delete episode files">
  <form onsubmit={deletePicked}>
    <p>Delete {files.length === 1 ? 'the file' : `the ${formatCount(files.length)} files`} of the selected episodes of <strong>{series?.title} {title}</strong> ({gb(files.reduce((n, e) => n + (e.size ?? 0), 0))})?</p>
    {#if alsoGone.length}<p class="warning small">{alsoGone.map(code).join(', ')} {alsoGone.length === 1 ? 'is' : 'are'} in the same files, so {alsoGone.length === 1 ? 'it goes' : 'they go'} too.</p>{/if}
    <p class="muted small">Sonarr deletes the files from disk (or moves them to its recycle bin, if one is set). The episodes stay in Sonarr. This cannot be undone here.</p>
    <div class="actions">
      <button type="button" onclick={() => (deletingPicked = false)}>Cancel</button>
      <button class="danger">Delete</button>
    </div>
  </form>
</Modal>

<Modal bind:open={() => removingEncoded !== null, (v) => { if (!v) removingEncoded = null; }} title="Delete encoded copy">
  <form onsubmit={confirmRemoveEncoded}>
    <p>Delete the encoded copy of <strong>{series?.title} {removingEncoded ? code(removingEncoded) : ''}</strong>?</p>
    <p class="muted small">Only the encoded file in the video folder is deleted; the original stays in Sonarr. This can't be undone.</p>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (removingEncoded = null)}>Cancel</button>
      <button class="danger" disabled={busy}>Delete encoded copy</button>
    </div>
  </form>
</Modal>

<style>
  .tick { width: 1%; }
  .copy { display: inline-flex; flex-wrap: wrap; align-items: center; gap: 0.35rem; }
  .divide { width: 1px; height: 1.1rem; margin: 0 0.35rem; background: var(--border); }
  .season-nav { display: flex; flex-wrap: wrap; gap: 0.4rem; margin-bottom: 1rem; }
  .season-nav a { padding: 0.15rem 0.6rem; border: 1px solid var(--border); border-radius: 999px; color: var(--text); text-decoration: none; }
  @media not ((hover: none) and (pointer: coarse)) { .season-nav a:hover { border-color: var(--accent); color: var(--accent); } } /* MOB-12 */
  @media (pointer: coarse) { .season-nav a { display: inline-flex; align-items: center; min-height: 44px; padding-inline: 0.9rem; } } /* MOB-25: tap size */
  .season-nav a.current { background: var(--accent); border-color: var(--accent); color: var(--accent-text); }
</style>
