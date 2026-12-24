<script lang="ts">
  import { get, message } from '../lib/api';
  import { enqueue, player, playNow, randomTracks, save, setContinuous, type Picked } from '../lib/player.svelte';
  import { toast } from '../lib/toast.svelte';
  import Modal from './Modal.svelte';
  import { formatCount } from '../lib/count';
  import LoadError from './LoadError.svelte';

  // PLAY-30: random songs of a genre, an artist and / or under a length, to play now or add to the queue. `playing`: the artist of the
  // song in the player, a click away. The choices stay for the next time it's opened.
  // `button = false`: no button of its own; open it with show().
  let { id, playing = null, button = true }: { id: string; playing?: { id: number; name: string } | null; button?: boolean } = $props();

  interface Filters { genres: { name: string; songs: number }[]; artists: { id: number; name: string; songs: number }[] }
  let open = $state(false);
  let filters = $state<Filters | null>(null);
  let genre = $state('');
  let artistId = $state(0);
  let minutes = $state<number | null>(null);
  let count = $state<number | null>(25);
  let keep = $state(false); // PLAY-31: turn continuous play on, for songs like these
  let error = $state('');
  let busy = $state(false);

  export async function show() {
    [error, filters, open] = ['', null, true];
    try {
      const found = await get<Filters>(`/api/instances/${id}/song-filters`);
      // a choice made for another Lidarr, or since gone
      if (!found.genres.some((g) => g.name === genre)) genre = '';
      if (!found.artists.some((a) => a.id === artistId)) artistId = 0;
      filters = found;
    } catch (e) {
      error = message(e);
    }
  }

  async function pick(add: boolean) {
    busy = true;
    error = '';
    try {
      const artist = filters?.artists.find((a) => a.id === artistId)?.name;
      const picked: Picked | null = !genre && !artist && !minutes ? null : { instanceId: id, genre, artistId, maxSeconds: minutes ? Math.round(minutes * 60) : 0,
        what: `${genre ? `${genre} ` : ''}songs${artist ? ` by ${artist}` : ''}${minutes ? ` under ${minutes} ${minutes === 1 ? 'minute' : 'minutes'}` : ''}` };
      const songs = await randomTracks(id, count || 25, picked ?? {});
      if (!songs.length) return void (error = 'No downloaded songs match. Try another genre or artist, or a longer length.');
      open = false;
      if (add) {
        enqueue(songs);
        toast(`Added ${formatCount(songs.length)} ${songs.length === 1 ? 'song' : 'songs'} to the queue.`);
        if (keep && !player.continuous) setContinuous(id, picked);
      } else {
        playNow(songs);
        if (keep || player.continuous) setContinuous(id, picked);
        else {
          player.picked = picked; // for continuous play, if it's turned on while these play
          save();
        }
      }
    } catch (e) {
      error = message(e);
    } finally {
      busy = false;
    }
  }
</script>

{#if button}<button type="button" onclick={show}>By genre, artist or length…</button>{/if}

<Modal bind:open title="Play songs by genre, artist or length">
  {#if filters && !filters.artists.length}
    <p class="muted">RnHuntarr hasn't recorded this Lidarr's songs yet. It does so in the background after it starts; try again in a few minutes.</p>
  {:else if filters}
    <form onsubmit={(e) => { e.preventDefault(); pick(false); }}>
      <label>Genre
        <select bind:value={genre} disabled={!filters.genres.length}>
          <option value="">{filters.genres.length ? 'Any genre' : 'Lidarr has no genres for these songs'}</option>
          {#each filters.genres as g (g.name)}<option value={g.name}>{g.name} ({formatCount(g.songs)})</option>{/each}
        </select>
      </label>
      <label>Artist
        <select bind:value={artistId}>
          <option value={0}>Any artist</option>
          {#each filters.artists as a (a.id)}<option value={a.id}>{a.name} ({formatCount(a.songs)})</option>{/each}
        </select>
      </label>
      {#if playing && playing.id !== artistId && filters.artists.some((a) => a.id === playing.id)}
        <p class="small now"><button type="button" class="link" onclick={() => (artistId = playing.id)}>Use {playing.name}</button> <span class="muted">(playing now)</span></p>
      {/if}
      <div class="numbers">
        <label>Shorter than (minutes)<input type="number" min="0.5" max="600" step="0.5" placeholder="Any length" bind:value={minutes} /></label>
        <label>How many songs<input type="number" min="1" max="200" required bind:value={count} /></label>
      </div>
      {#if player.continuous}
        <p class="muted small">Continuous play is on: with Play, it goes on with songs like these.</p>
      {:else}
        <label class="check"><input type="checkbox" bind:checked={keep} /> Keep playing songs like these when the queue runs out</label>
      {/if}
      <p class="muted small">Songs come in a random order, without the ones you disliked.</p>
      {#if error}<p class="error small" role="alert">{error}</p>{/if}
      <div class="actions">
        <button type="button" disabled={busy} onclick={(e) => e.currentTarget.form?.reportValidity() && pick(true)}>Add to queue</button>
        <button class="primary" disabled={busy}>{busy ? 'Picking…' : 'Play'}</button>
      </div>
    </form>
  {:else if error}<LoadError small text={error} retry={show} />
  {:else}<p class="muted small" role="status">Loading…</p>{/if}
</Modal>

<style>
  .numbers { display: grid; grid-template-columns: 1fr 1fr; gap: 0.75rem; }
  .now { margin: -0.4rem 0 0; }
</style>
