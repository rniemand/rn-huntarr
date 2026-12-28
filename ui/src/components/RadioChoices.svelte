<script lang="ts">
  import { get, message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { startRadio, type Picked, type QueueItem } from '../lib/player.svelte';
  import LoadError from './LoadError.svelte';

  // PLAY-33: the radios to start from a song: its artist's, and one per genre Lidarr gives it. Says what went wrong itself: the
  // pop-out player shows it too, and toasts are in the main window. from: as startRadio's; known: an artist's own genres, without a song.
  let { track, from, known, onstart }: { track: Pick<QueueItem, 'instanceId' | 'artistId' | 'artist' | 'trackId'>; from?: QueueItem | null; known?: string[]; onstart: () => void } = $props();

  const url = $derived(!known && track.trackId != null ? `/api/instances/${track.instanceId}/songs/${track.trackId}/genres` : null);
  let tries = $state(0);
  const genres = $derived.by(() => { void tries; return url ? get<string[]>(url) : Promise.resolve(known ?? []); });
  let busy = $state(false);
  let error = $state('');

  async function start(name: string, filter: Pick<Picked, 'genre' | 'artistId' | 'what'>) {
    [busy, error] = [true, ''];
    try {
      if (await startRadio({ instanceId: track.instanceId, ...filter }, name, from)) onstart();
      else error = `No songs found for ${name} radio. RnHuntarr may still be recording this Lidarr's songs.`;
    } catch (e) {
      error = message(e);
    } finally {
      busy = false;
    }
  }
</script>

{#snippet choice(icon: string, name: string, kind: string, onclick: () => void)}
  <li><button type="button" disabled={busy} {onclick}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span><span class="name">{name} radio</span><span class="muted small">{kind}</span>
  </button></li>
{/snippet}

<ul>
  {#if track.artistId}{@render choice(icons.artist, track.artist, 'Artist', () => start(track.artist, { artistId: track.artistId, what: `songs by ${track.artist}` }))}{/if}
  {#await genres}
    <li class="muted small" role="status">Loading the genres…</li>
  {:then names}
    {#each names as name (name)}{@render choice(icons.genre, name, 'Genre', () => start(name, { genre: name, what: `${name} songs` }))}{:else}
      <li class="muted small">No genres are known for this {known ? 'artist' : 'song'}.</li>
    {/each}
  {:catch e}
    <li><LoadError small text={message(e)} retry={() => { tries++; }} /></li>
  {/await}
</ul>
{#if error}<p class="error small" role="alert">{error}</p>{/if}

<style>
  ul { list-style: none; margin: 0; padding: 0; }
  li:not(:has(button)) { padding: 0.35rem 0.5rem; }
  button { display: flex; align-items: center; gap: 0.5rem; width: 100%; min-height: 0; padding: 0.35rem 0.5rem; border: none; background: none;
    color: var(--text); text-align: left; }
  @media (hover: none) and (pointer: coarse) { button { min-height: 44px; } }
  button:hover:not(:disabled) { background: var(--hover); }
  .icon { flex: none; width: 1rem; height: 1rem; background: currentColor; mask: no-repeat center / contain; }
  .name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  p { margin: 0.25rem 0.5rem; }
</style>
