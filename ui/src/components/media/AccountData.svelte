<script lang="ts">
  import { api, message } from '../../lib/api';
  import { formatCount } from '../../lib/count';
  import { toast } from '../../lib/toast.svelte';
  import Modal from '../Modal.svelte';

  // USERS-45: what this account made here as one file, and reading such a file in: first what it would add, then doing it.
  interface Added { history: number; thumbs: number; my_list: number; lists: number; playlists: number; likes: number; not_for_me: number; missing_count: number; missing: string[] }
  let open = $state(false);
  let file = $state.raw<File | null>(null);
  let found = $state.raw<Added | null>(null);
  let error = $state('');
  let busy = $state(false);
  const count = (n: number, one: string, more = `${one}s`) => n > 0 && `${formatCount(n)} ${n === 1 ? one : more}`;
  const things = (r: Added) => [count(r.history, 'time watched', 'times watched'), count(r.thumbs, 'thumb'), count(r.my_list, 'title on My List', 'titles on My List'), count(r.lists, 'list'), count(r.playlists, 'playlist'),
    count(r.likes, 'liked song'), count(r.not_for_me, 'title that is not for you', 'titles that are not for you')].filter((x) => !!x);
  async function send(save: boolean) {
    const of = file!;
    [busy, error] = [true, ''];
    try {
      const r = await api<Added>('POST', `/api/media/data?save=${save}`, of);
      if (of !== file) return;
      found = r;
      if (!save) return;
      open = false;
      toast('Your data is in. Nothing you already had was changed.');
    } catch (e) {
      if (of === file) error = message(e);
    } finally {
      if (of === file) busy = false;
    }
  }
  function pick(e: Event & { currentTarget: HTMLInputElement }) {
    [file, found, error] = [e.currentTarget.files?.[0] ?? null, null, ''];
    if (file) void send(false);
  }
</script>

<div class="row">
  <div><strong>Your data</strong><span class="muted small">Your history, thumbs, lists, playlists and liked songs in one file, to keep or to read in on another RnHuntarr.</span></div>
  <span class="both"><a href="/api/media/data" download target="_blank" rel="noopener">Download</a> <button type="button" onclick={() => ([open, file, found, error] = [true, null, null, ''])}>Read in a file</button></span>
</div>
<Modal bind:open title="Read in your data">
  <p>Pick the file you downloaded from the Account page of this or another RnHuntarr. It only adds: what you have here stays as it is.</p>
  <input type="file" accept=".json" aria-label="The downloaded file" disabled={busy} onchange={pick} />
  {#if error}<p class="error" role="alert">{error}</p>{/if}
  {#if busy && !found}<p role="status">Looking up what is in it…</p>{/if}
  {#if found}
    {#if things(found).length}<p role="status">New here:</p><ul>{#each things(found) as t (t)}<li>{t}</li>{/each}</ul>
    {:else}<p role="status">Nothing in it is new here.</p>{/if}
    {#if found.missing_count}
      <details><summary>{count(found.missing_count, 'title or song', 'titles and songs')} not found here</summary>
        <ul>{#each found.missing as m (m)}<li>{m}</li>{/each}</ul>{#if found.missing_count > found.missing.length}<p class="muted small">And {formatCount(found.missing_count - found.missing.length)} more.</p>{/if}</details>
    {/if}
  {/if}
  <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button>
    <button type="button" class="primary" disabled={busy || !found || !things(found).length} onclick={() => send(true)}>{busy && found ? 'Adding…' : 'Add it'}</button></div>
</Modal>

<style>
  .row { display: flex; align-items: center; justify-content: space-between; gap: 1rem; padding: 1rem 0; }
  .row > div { display: flex; flex-direction: column; gap: 0.2rem; }
  .both { display: flex; flex: none; max-width: 50%; flex-wrap: wrap; align-items: center; justify-content: flex-end; gap: 0.5rem 1rem; }
  ul { max-height: 30vh; overflow-y: auto; overflow-wrap: anywhere; }
  .actions { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 1rem; }
</style>
