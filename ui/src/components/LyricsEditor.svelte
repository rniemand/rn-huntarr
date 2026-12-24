<script lang="ts">
  import { message } from '../lib/api';
  import { findLyrics, saveLyrics, deleteLyrics, type Lyrics, type LyricsTrack } from '../lib/lyrics.svelte';
  import LoadError from './LoadError.svelte';

  // LYR-03: one track's lyrics, in a modal: view, add, edit, delete, or look them up again once deleted or not found.
  let { track, duration }: { track: LyricsTrack; duration: number } = $props();
  let lyrics = $state<Lyrics | null>(null);
  let mode = $state<'view' | 'edit' | 'delete'>('view');
  let draft = $state('');
  let busy = $state(false);
  let error = $state('');

  async function run(action: () => Promise<Lyrics>) {
    busy = true;
    error = '';
    try {
      lyrics = await action();
      mode = 'view';
    } catch (e) {
      error = message(e);
    } finally {
      busy = false;
    }
  }
  const find = () => run(() => findLyrics(track, duration));
  find();

  function edit() {
    draft = lyrics?.text ?? '';
    mode = 'edit';
  }
</script>

{#if error && !lyrics && mode === 'view'}<LoadError small text={error} retry={find} />{:else if error}<p class="error small" role="alert">{error}</p>{/if}
{#if mode === 'edit'}
  <form onsubmit={(e) => { e.preventDefault(); run(() => saveLyrics(track, draft)); }}>
    <textarea rows="16" maxlength="50000" required aria-label={`Lyrics of ${track.title}`} bind:value={draft}></textarea>
    <p class="muted small">Start each line with its time, such as [01:23.45], and the player follows along. Plain text works too.</p>
    <div class="actions">
      <button type="button" onclick={() => { error = ''; mode = 'view'; }}>Cancel</button>
      <button class="primary" disabled={busy || !draft.trim()}>Save</button>
    </div>
  </form>
{:else if busy && !lyrics}
  <p class="muted" role="status">Looking for lyrics…</p>
{:else}
  {#if lyrics?.text}
    <p class="muted small">{lyrics.lines[0]?.time != null ? 'Synced: the player follows along.' : 'Not synced: the player shows them as plain text.'}</p>
    <div class="text">{lyrics.lines.map((l) => l.text).join('\n')}</div>
  {:else if lyrics}
    <p class="muted">No lyrics for this song.</p>
  {/if}
  {#if mode === 'delete'}
    <p>Delete these lyrics? They won't be looked up again unless you ask for it here.</p>
    <div class="actions">
      <button type="button" onclick={() => (mode = 'view')}>Cancel</button>
      <button type="button" class="danger" disabled={busy} onclick={() => run(() => deleteLyrics(track))}>Delete</button>
    </div>
  {:else}
    <div class="actions">
      {#if lyrics?.text}
        <button type="button" onclick={edit}>Edit</button>
        <button type="button" class="danger" onclick={() => (mode = 'delete')}>Delete</button>
      {:else}
        <button type="button" onclick={edit}>Add lyrics</button>
        <button type="button" disabled={busy} onclick={() => run(() => findLyrics(track, duration, true))}>{busy ? 'Looking…' : 'Look up'}</button>
      {/if}
    </div>
  {/if}
{/if}

<style>
  textarea { width: 100%; box-sizing: border-box; }
  .text { max-height: 55vh; overflow-y: auto; white-space: pre-wrap; margin-bottom: 1rem; }
</style>
