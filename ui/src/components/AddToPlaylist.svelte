<script lang="ts">
  import { post, message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { playlists, loadPlaylists, addToPlaylist, songCount, type Playlist, type SongIn } from '../lib/playlists.svelte';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';
  import { toast } from '../lib/toast.svelte';
  import LoadError from './LoadError.svelte';

  // QUEUE-06: an Add to playlist button: a modal lists the playlists (or makes a new one) and adds `songs` to the end of the
  // one picked; songs already in it are skipped. What happened shows as a toast (UI-22), or goes to `onresult`.
  // `button = false` (UI-31's song menu): no button of its own; open it with show().
  let { songs, label = '', text, button = true, labelled = false, onresult = (ok, text) => toast(text, ok) }: { songs: () => SongIn[]; label?: string; text?: string; button?: boolean; labelled?: boolean; onresult?: (ok: boolean, text: string) => void } = $props();

  let open = $state(false);
  let busy = $state(false);
  let name = $state('');
  let error = $state('');

  export function show() {
    [error, name, open] = ['', '', true];
    loadPlaylists();
  }

  async function run(action: () => Promise<string>) {
    busy = true;
    error = '';
    try {
      onresult(true, await action());
      open = false;
    } catch (e) {
      error = message(e);
    } finally {
      busy = false;
    }
  }
  const pick = (p: Playlist) => run(() => addToPlaylist(p, songs()));
  function create(e: SubmitEvent) {
    e.preventDefault();
    run(async () => {
      const list = songs();
      await post('/api/saved-queues', { name, tracks: list });
      loadPlaylists();
      return `Made the playlist “${name.trim()}” with ${songCount(list.length)}.`;
    });
  }
</script>

{#if button}<IconButton plain={!labelled} {labelled} icon={icons.playlistAdd} {text} {label} onclick={show} />{/if}

<Modal bind:open title="Add to playlist">
  {#if playlists.error}<LoadError small text={playlists.error} retry={loadPlaylists} />{/if}
  {#if playlists.list?.length}
    <ul class="picks">
      {#each playlists.list as p (p.id)}
        <li><button type="button" disabled={busy} onclick={() => pick(p)}>{p.name} <span class="muted small">{songCount(p.track_count)}</span></button></li>
      {/each}
    </ul>
  {:else if playlists.list}
    <p class="muted small">No playlists yet: make one below.</p>
  {/if}
  <form class="new" onsubmit={create}>
    <input bind:value={name} maxlength="100" placeholder="New playlist" aria-label="Name of a new playlist" />
    <button type="submit" disabled={busy || !name.trim()}>Create and add</button>
  </form>
  {#if error}<p class="error small" role="alert">{error}</p>{/if}
</Modal>

<style>
  .picks { list-style: none; margin: 0 0 0.75rem; padding: 0; display: grid; gap: 0.3rem; max-height: 50vh; overflow: auto; }
  .picks button { width: 100%; text-align: left; display: flex; justify-content: space-between; gap: 0.5rem; }
  .new { flex-direction: row; gap: 0.5rem; }
  .new input { flex: 1; min-width: 0; }
</style>
