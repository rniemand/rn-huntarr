<script lang="ts">
  import { api, get, message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { titles } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';

  // MEDIA-14: puts a movie or show on My List, or takes it off.
  let { id, itemId, title }: { id: string; itemId: string; title: string } = $props();
  const path = $derived(`/api/media/${id}/list/${itemId}`);
  let listed = $state<boolean>();
  let busy = $state(false);
  $effect(() => {
    get<{ listed: boolean }>(path).then((r) => (listed = r.listed)).catch((e) => toast(message(e), false));
  });
  async function toggle() {
    busy = true;
    try {
      await api(listed ? 'DELETE' : 'PUT', path);
      listed = !listed;
      if (titles.data) await titles.read.load(); // so the list behind this page has it
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if listed !== undefined}
  <IconButton labelled icon={listed ? icons.monitored : icons.playlistAdd} {busy} onclick={toggle} text={listed ? 'On My List' : 'My List'}
    label={listed ? `Remove ${title} from My List` : `Add ${title} to My List`} />
{/if}
