<script lang="ts">
  import { message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { sizeText } from '../../lib/offline.svelte';
  import { isWhole, partsOf, removeVideo, savedVideos, saveVideos, stopVideos, videos, type SavedVideo } from '../../lib/savedVideos.svelte';
  import { clock } from '../../lib/scrub.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';
  import SavedPlayer from './SavedPlayer.svelte';

  // MEDIA-75: the videos on this device. away: RnHuntarr is out of reach.
  let { away = false }: { away?: boolean } = $props();
  const list = $derived(savedVideos());
  let playing = $state<SavedVideo | null>(null);
  let removing = $state<SavedVideo | null>(null);
  let busy = $state(false);
  const failed = (e: unknown) => toast(message(e), false);
  const part = (v: SavedVideo) => v.done / partsOf(v);
  const says = (v: SavedVideo) => [`${v.height}p`, sizeText(v.size), !isWhole(v) ? (videos.saving === v.id ? `${Math.floor(part(v) * 100)}% saved` : videos.saving !== null ? 'waiting for its turn' : `stopped at ${Math.floor(part(v) * 100)}%`)
    : v.place > 30 && v.place < v.duration * 0.9 ? `stopped at ${clock(v.place)}` : v.watched ? 'watched' : '', v.bare && 'without subtitles'].filter(Boolean).join(' · ');
  async function remove(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    try {
      await removeVideo(removing!.id);
      removing = null;
    } catch (e) {
      failed(e);
    } finally {
      busy = false;
    }
  }
</script>

{#if videos.saving !== null}<p role="status">Saving on this device… Keep RnHuntarr open. <button type="button" class="link" onclick={stopVideos}>Stop</button></p>
{:else if list.some((v) => !isWhole(v)) && !away}<p>{#if videos.error}<span class="error" role="alert">{videos.error}</span>{:else}Not everything is saved yet.{/if} <button type="button" class="link" onclick={() => saveVideos().catch(failed)}>Go on saving</button></p>{/if}
<ul class="card">
  {#each list as v (v.id)}
    <li>
      <div class="what">
        <strong>{v.title}</strong>
        <span class="muted small">{says(v)}</span>
        {#if !isWhole(v)}<progress max="1" value={part(v)} aria-label={`Saving ${v.title}`}></progress>{/if}
      </div>
      {#if isWhole(v)}<IconButton labelled tone="primary" icon={icons.play} label={`Play ${v.title}`} text="Play" onclick={() => (playing = v)} />{/if}
      <IconButton icon={icons.clear} label={`Remove ${v.title} from this device`} onclick={() => (removing = v)} />
    </li>
  {/each}
</ul>
{#if playing}<SavedPlayer video={playing} onclose={() => (playing = null)} />{/if}

<Modal bind:open={() => removing !== null, (o) => { if (!o) removing = null; }} title="Remove from this device">
  <form onsubmit={remove}>
    <p>Remove <strong>{removing?.title}</strong> from this device? {away ? "You can't save it again until RnHuntarr is back." : 'It stays in the library.'}</p>
    <div class="actions"><button type="button" onclick={() => (removing = null)}>Cancel</button><button class="danger" disabled={busy}>Remove</button></div>
  </form>
</Modal>

<style>
  ul { list-style: none; margin: 0 0 1.5rem; padding: 0; max-width: 60rem; }
  li { display: flex; align-items: center; gap: 0.6rem; padding: 0.75rem 1rem; }
  li + li { border-top: 1px solid var(--border); }
  .what { flex: 1; min-width: 0; display: grid; gap: 0.25rem; overflow-wrap: anywhere; }
  progress { width: 100%; accent-color: var(--accent); }
</style>
