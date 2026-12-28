<script lang="ts">
  import { api, get, message, put } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { toast } from '../../lib/toast.svelte';
  import { names } from '../../lib/together';
  import IconButton from '../IconButton.svelte';
  import Who from '../Who.svelte';

  // MEDIA-40: a thumb up or down for a movie or show; pressed again it's taken back.
  let { id, itemId, title }: { id: string; itemId: string; title: string } = $props();
  const path = $derived(`/api/media/${id}/rating/${itemId}`);
  let up = $state<boolean | null>();
  let others = $state<string[]>([]); // MEDIA-93
  let busy = $state(false);
  $effect(() => {
    get<{ up: boolean | null; others: string[] }>(path).then((r) => ([up, others] = [r.up, r.others])).catch((e) => toast(message(e), false));
  });
  async function rate(to: boolean) {
    const next = up === to ? null : to;
    busy = true;
    try {
      await (next === null ? api('DELETE', path) : put(path, { up: next }));
      up = next;
      if (next !== null) toast(next ? `Home will suggest more like ${title}.` : `Home won't suggest ${title}, or others because of it.`);
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if up !== undefined}
  <span class="thumbs" role="group" aria-label={`Your opinion of ${title}`}>
    <IconButton icon={up === true ? icons.thumbUpOn : icons.thumbUp} on={up === true} disabled={busy} label={up === true ? 'Take back the thumb up' : 'Thumb up: more like this'} onclick={() => rate(true)} />
    <IconButton icon={up === false ? icons.dislikeOn : icons.dislike} on={up === false} disabled={busy} label={up === false ? 'Take back the thumb down' : 'Thumb down: less like this'} onclick={() => rate(false)} />
  </span>
  {#if others.length}<span class="others small">{#each others as name (name)}<Who bare {name} />{/each}<span>{names(others)} liked this</span></span>{/if}
{/if}

<style>
  .others { display: inline-flex; flex-wrap: wrap; align-items: center; gap: 0.35rem; }
  .thumbs { display: inline-flex; gap: 0.6rem; }
</style>
