<script lang="ts">
  import { message } from '../../lib/api';
  import { onDay } from '../../lib/media';
  import type { MissingAlbum } from '../../lib/mixes';
  import { askFor } from '../../lib/requests.svelte';
  import { session } from '../../lib/session.svelte';
  import { toast } from '../../lib/toast.svelte';
  import MediaRow from './MediaRow.svelte';

  // REQ-31: an artist's albums that aren't here, to ask for; an admin has Lidarr get them from the album's page there.
  let { id, artistId, artist, albums }: { id: string; artistId: string; artist: string; albums: MissingAlbum[] } = $props();
  let asked = $state<Record<number, true>>({});
  let working = $state<number | null>(null);
  const about = (a: MissingAlbum) => [a.release_date && (Date.parse(a.release_date) > Date.now() ? `Out ${onDay(`${a.release_date.slice(0, 10)}T00:00`)}` : a.release_date.slice(0, 4)), a.type !== 'Album' && a.type].filter(Boolean).join(' · ');
  async function ask(a: MissingAlbum) {
    working = a.id;
    try {
      toast(await askFor(id, 0, `${a.title} by ${artist}`, null, { mbid: a.mbid, album: true }));
      asked[a.id] = true;
    } catch (e) {
      toast(message(e), false);
    } finally {
      working = null;
    }
  }
</script>

<MediaRow title="Not here yet" list={albums} key={(a) => String(a.id)}>
  {#snippet card(a)}
    <div class="album">
      <span class="cover">{#if a.cover}<img src={a.cover} alt="" loading="lazy" onerror={(e) => (e.currentTarget as HTMLElement).remove()} />{/if}</span>
      <span class="name" title={a.title}>{a.title}</span>
      <span class="muted small">{about(a)}</span>
      {#if a.wanted}<span class="badge">Being looked for</span>
      {:else if asked[a.id] || a.asked}<span class="badge good">Requested</span>
      {:else if session.role === 'admin'}<a class="small" href={`/lidarr/${id}/${artistId}/${a.id}`} aria-label={`Open ${a.title} in the Lidarr library`}>In Lidarr</a>
      {:else}<button type="button" disabled={working !== null} aria-label={`Request ${a.title}`} onclick={() => ask(a)}>Request</button>{/if}
    </div>
  {/snippet}
</MediaRow>

<style>
  .album { display: flex; flex-direction: column; align-items: flex-start; gap: 0.2rem; min-width: 0; }
  .cover { display: block; width: 100%; aspect-ratio: 1; overflow: hidden; background: var(--panel-2); border: 1px solid var(--border); border-radius: var(--radius-sm); }
  img { width: 100%; height: 100%; object-fit: cover; display: block; opacity: 0.6; }
  .name { max-width: 100%; font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
</style>
