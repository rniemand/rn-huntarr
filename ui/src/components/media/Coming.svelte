<script lang="ts">
  import { get } from '../../lib/api';
  import { poller } from '../../lib/poll';
  import { releaseText, timeLeft, type Release } from '../../lib/requests.svelte';

  // MEDIA-66: a movie that isn't here: when it is out, and how far its download is. An extra: when it can't be read the page just goes without.
  let { id, itemId, title, onhere }: { id: string; itemId: string; title: string; onhere: () => void } = $props(); // the page is built again for each
  interface MovieComing { release: Release | null; progress: number | null; seconds_left: number | null; wanted: boolean }
  let coming = $state<MovieComing | null>(null);
  const poll = poller(async () => {
    const had = coming?.progress != null;
    coming = await get<MovieComing>(`/api/media/${id}/coming/${itemId}`).catch(() => coming);
    if (had && coming?.progress == null) onhere(); // it left the queue: it may be here
  }, 30000);
  $effect(() => { void poll.run(); return poll.start(); });
</script>

{#if coming?.progress != null}
  <p role="status">Downloading {Math.floor(coming.progress * 100)}%{coming.seconds_left ? ` · ${timeLeft(coming.seconds_left)}` : ''}</p>
  <progress value={coming.progress} aria-label={`Download of ${title}`}></progress>
{:else if coming?.release}
  <p><strong>{releaseText(coming.release)}</strong>{coming.wanted ? '. It is downloaded once it can be found.' : '.'}</p>
{:else if coming}
  <p>{coming.wanted ? 'It is looked for, and downloaded once it is found.' : 'It isn\'t looked for now.'}</p>
{/if}

<style>
  progress { width: min(20rem, 100%); }
</style>
