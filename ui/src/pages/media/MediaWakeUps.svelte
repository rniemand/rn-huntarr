<script lang="ts">
  import { api, get, message, post, put } from '../../lib/api';
  import type { Device } from '../../lib/cast.svelte';
  import { loadPlaylists, playlists } from '../../lib/playlists.svelte';
  import { matches } from '../../lib/library';
  import { allAlbums } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import { daysText, nextText, week, type WakeUp } from '../../lib/wakeUps';
  import LoadError from '../../components/LoadError.svelte';
  import Modal from '../../components/Modal.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';

  // CAST-17: a playlist that starts by itself on a speaker or TV, quietly, and gets louder.
  let read = $state.raw<{ now: string; list: WakeUp[] } | null>(null);
  let error = $state('');
  let busy = $state(0);
  const load = async () => {
    try {
      [read, error] = [await get<{ now: string; list: WakeUp[] }>('/api/wake-ups'), ''];
    } catch (e) {
      error = message(e);
    }
  };
  void load();
  loadPlaylists();

  let open = $state(false);
  let edit = $state<Pick<WakeUp, 'playlist_id' | 'device' | 'at' | 'days' | 'volume' | 'shuffle' | 'album_instance_id' | 'album_id'> & { id: number; album: string }>({ id: 0, album: '', album_instance_id: null, album_id: 0, playlist_id: 0, device: '', at: '07:00', days: 62, volume: 30, shuffle: true });
  let was = $state.raw<WakeUp | null>(null);
  let devices = $state.raw<{ id: string; name: string }[] | null>(null);
  let problem = $state('');
  async function look(again: boolean) {
    devices = null;
    try {
      const found = (await get<{ devices: Device[] }>(`/api/cast/devices${again ? '?again=true' : ''}`)).devices;
      devices = was && !found.some((d) => d.id === was!.device) ? [{ id: was.device, name: `${was.device_name} (doesn't answer now)` }, ...found] : found;
      if (!edit.device) edit.device = devices[0]?.id ?? '';
    } catch (e) {
      [devices, problem] = [[], message(e)];
    }
  }
  // CAST-19: an album in place of a playlist: found by a few words
  const anAlbum = -2;
  let words = $state('');
  const found = $derived(words.trim() ? (allAlbums.data?.albums ?? []).filter((a) => matches(`${a.title} ${a.artist}`, words)) : []);
  $effect(() => { if (open && edit.playlist_id === anAlbum) allAlbums.read.load().catch((e) => (problem = message(e))); });
  function start(w: WakeUp | null) {
    words = '';
    [was, problem, open] = [w, '', true];
    edit = w ? { id: w.id, album: w.album_id ? (w.playlist ?? '') : '', album_instance_id: w.album_instance_id, album_id: w.album_id, playlist_id: w.album_id ? anAlbum : w.playlist === null ? -1 : w.playlist_id, device: w.device, at: w.at.slice(0, 5), days: w.days, volume: w.volume, shuffle: w.shuffle }
      : { id: 0, album: '', album_instance_id: null, album_id: 0, playlist_id: playlists.list?.[0]?.id ?? 0, device: '', at: '07:00', days: 62, volume: 30, shuffle: true };
    void look(false);
  }
  const body = (w: Omit<typeof edit, 'id' | 'album'>, enabled: boolean) => ({ ...(w.album_id ? { playlist_id: 0, album_instance_id: w.album_instance_id, album_id: w.album_id } : { playlist_id: w.playlist_id }), device: w.device, at: `${w.at.slice(0, 5)}:00`, days: w.days, volume: w.volume, shuffle: w.shuffle, enabled });
  async function save(e: SubmitEvent) {
    e.preventDefault();
    [busy, problem] = [-1, ''];
    try {
      await (edit.id ? put(`/api/wake-ups/${edit.id}`, body(edit, was?.enabled ?? true)) : post('/api/wake-ups', body(edit, true)));
      open = false;
      await load();
    } catch (err) {
      problem = message(err);
    } finally {
      busy = 0;
    }
  }
  async function run(w: WakeUp, what: () => Promise<unknown>, said = '', undo?: () => unknown) {
    busy = w.id;
    try {
      await what();
      if (said) toast(said, true, undo && { label: 'Undo', run: undo });
    } catch (e) {
      toast(message(e), false);
    } finally {
      await load();
      busy = 0;
    }
  }
</script>

<MediaHeader>
  <div class="page-head"><h1>Wake up to music</h1><div class="tools"><button type="button" class="primary" onclick={() => start(null)}>Add a time</button></div></div>
  <p class="muted">A playlist, an album or your liked songs starts by itself on a speaker or TV, quietly, and gets louder in three minutes. No phone or browser has to be on, but RnHuntarr, the speaker and your network do. So don't rely on it alone when you can't be late.</p>
  {#if error}
    <LoadError text={error} retry={load} />
  {:else if !read}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else}
    {#each read.list as w (w.id)}
      <section class="card" class:off={!w.enabled}>
        <div class="what">
          <h2>{w.at.slice(0, 5)} <span class="muted small">{daysText(w.days)}</span></h2>
          <p>{w.playlist ?? 'The playlist is gone: pick another'} on {w.device_name}, volume {w.volume}%{w.shuffle ? ', shuffled' : ''}</p>
          <p class="muted small">{w.next ? `${w.skipped ? `Skips ${nextText(w.skipped, read.now)}. ` : ''}Next: ${nextText(w.next, read.now)}` : 'Off'}</p>
        </div>
        <div class="buttons">
          <button type="button" aria-pressed={w.enabled} disabled={busy !== 0 || w.playlist === null} aria-label={`${w.enabled ? 'Turn off' : 'Turn on'} ${w.at.slice(0, 5)}`}
            onclick={() => run(w, () => put(`/api/wake-ups/${w.id}`, body(w, !w.enabled)))}>{w.enabled ? 'Turn off' : 'Turn on'}</button>
          {#if w.skipped}<button type="button" disabled={busy !== 0} onclick={() => run(w, () => post(`/api/wake-ups/${w.id}/skip`, { skip: false }))}>Don't skip</button>
          {:else if w.days && w.next}<button type="button" disabled={busy !== 0} aria-label={`Skip the next ${w.at.slice(0, 5)}`} onclick={() => run(w, () => post(`/api/wake-ups/${w.id}/skip`, { skip: true }))}>Skip the next one</button>{/if}
          <button type="button" disabled={busy !== 0} aria-label={`Change ${w.at.slice(0, 5)}`} onclick={() => start(w)}>Change</button>
          <button type="button" disabled={busy !== 0 || w.playlist === null} onclick={() => run(w, () => post(`/api/wake-ups/${w.id}/try`), `Playing on ${w.device_name}. Stop it from the remote at the bottom of the page.`)}>{busy === w.id ? 'Starting…' : 'Try it now'}</button>
          <button type="button" class="danger" disabled={busy !== 0} aria-label={`Delete ${w.at.slice(0, 5)}`} onclick={() => run(w, () => api('DELETE', `/api/wake-ups/${w.id}`), `Deleted ${w.at.slice(0, 5)}.`,
            () => run(w, () => post(`/api/wake-ups/${w.id}/restore`)))}>Delete</button>
        </div>
      </section>
    {:else}
      <p>No times yet.</p>
    {/each}
    <p class="muted small">Times go by the server's clock, where it is {read.now.slice(11, 16)} now.</p>
  {/if}
</MediaHeader>

<Modal bind:open title={edit.id ? 'Change' : 'Add a time'}>
  <form onsubmit={save}>
    <label>Time <input type="time" required bind:value={edit.at} /></label>
    <fieldset>
      <legend>Days</legend>
      <div class="days">{#each week as [bit, name] (bit)}<button type="button" aria-pressed={(edit.days & bit) > 0} onclick={() => (edit.days ^= bit)}>{name}</button>{/each}</div>
      <p class="muted small">{edit.days ? daysText(edit.days) : 'No day picked: it plays once, the next time it is that late.'}</p>
    </fieldset>
    <label>Music <select required bind:value={edit.playlist_id} onchange={() => { [edit.album, edit.album_instance_id, edit.album_id] = ['', null, 0]; edit.shuffle = edit.playlist_id !== anAlbum; }}>
      {#if edit.playlist_id < 0}<option value={-1} disabled>Pick one</option>{/if}
      <option value={0}>Liked songs</option>
      <option value={anAlbum}>An album…</option>
      {#each playlists.list ?? [] as p (p.id)}<option value={p.id}>{p.name}</option>{/each}</select></label>
    {#if edit.playlist_id === anAlbum}
      {#if edit.album_id}<p>{edit.album} <button type="button" class="link" onclick={() => (edit.album_id = 0)}>Another album</button></p>
      {:else}
        <label>Which album? <input type="search" placeholder="Title or artist" bind:value={words} /></label>
        {#if !allAlbums.data}<p class="muted small" role="status">Loading your albums…</p>
        {:else if found.length}
          <div class="found">{#each found.slice(0, 8) as a (`${a.instance_id}/${a.id}`)}<button type="button" onclick={() => { edit.album = `${a.title} by ${a.artist}`; edit.album_instance_id = a.instance_id; edit.album_id = a.id; }}>{a.title} <span class="muted small">{a.artist}</span></button>{/each}</div>
          {#if found.length > 8}<p class="muted small">There are more: type a little more of it.</p>{/if}
        {:else if words.trim()}<p class="muted small">No album matches.</p>{/if}
      {/if}
    {/if}
    <label class="check"><input type="checkbox" bind:checked={edit.shuffle} /> Shuffle it</label>
    <label>Speaker or TV <select required disabled={!devices?.length} bind:value={edit.device}>{#each devices ?? [] as d (d.id)}<option value={d.id}>{d.name}</option>{/each}</select></label>
    {#if !devices}<p class="muted small" role="status">Looking for speakers and TVs…</p>
    {:else}<p class="small">{devices.length ? '' : 'No Chromecast answers now. Is it on? '}<button type="button" class="link" onclick={() => look(true)}>Look again</button></p>{/if}
    <label>Volume in the end: {edit.volume}% <input type="range" min="5" max="100" step="5" bind:value={edit.volume} /></label>
    {#if was && !was.enabled}<p class="muted small">This time is off, and stays off until you press Turn on.</p>{/if}
    {#if problem}<p class="error" role="alert">{problem}</p>{/if}
    <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button> <button class="primary" disabled={busy !== 0 || !edit.device || (edit.playlist_id === anAlbum ? !edit.album_id : edit.playlist_id < 0)}>Save</button></div>
  </form>
</Modal>

<style>
  section { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.75rem 1.5rem; margin-bottom: 1rem; max-width: 60rem; }
  .off .what { opacity: 0.65; }
  .what { min-width: 0; overflow-wrap: anywhere; }
  h2, .what p { margin: 0 0 0.25rem; }
  .buttons, .days { display: flex; flex-wrap: wrap; gap: 0.5rem; }
  .found { display: grid; gap: 0.35rem; }
  .found button { text-align: left; overflow-wrap: anywhere; }
  fieldset { margin: 0; padding: 0; border: 0; }
  fieldset p { margin: 0.4rem 0 0; }
  .days button { padding: 0.35rem 0.6rem; }
  .days button[aria-pressed='true'] { border-color: var(--accent); background: var(--accent); color: var(--accent-text); }
</style>
