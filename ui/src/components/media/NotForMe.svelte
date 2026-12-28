<script lang="ts">
  import { api, get, message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { because, titles } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';

  // MEDIA-97: a title this account doesn't want suggested; it stays in the library, and says nothing about what is like it.
  let { id, itemId, title }: { id: string; itemId: string; title: string } = $props();
  let hidden = $state<boolean>();
  let busy = $state(false);
  $effect(() => {
    get<{ hidden: boolean }>(`/api/media/${id}/rating/${itemId}`).then((r) => (hidden = r.hidden)).catch(() => {}); // Thumbs asks the same, and says why
  });
  async function set(to: boolean, undo = true) {
    busy = true;
    try {
      await api(to ? 'PUT' : 'DELETE', `/api/media/${id}/hidden/${itemId}`);
      hidden = to;
      toast(to ? `${title} isn't suggested to you any more.` : `${title} can be suggested to you again.`, true, undo ? { label: 'Undo', run: () => void set(!to, false) } : undefined);
      for (const kept of [titles, because]) if (kept.data) void kept.read.load().catch(() => {}); // so the pages behind this one have it
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if hidden !== undefined}
  <IconButton labelled icon={icons.ignore} on={hidden} {busy} onclick={() => set(!hidden)} text={hidden ? 'Not for me: on' : 'Not for me'}
    label={hidden ? `Suggest ${title} to me again` : `Not for me: don't suggest ${title} to me any more`} />
{/if}
