<script lang="ts">
  import { api, get, message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { pushOn, pushState, type PushState } from '../../lib/push';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';

  // NOTIFY-17: a message on this user's devices when a new episode is ready.
  let { id, seriesId, title }: { id: string; seriesId: string; title: string } = $props();
  const path = $derived(`/api/media/${id}/follow/${seriesId}`);
  let following = $state<boolean>();
  let busy = $state(false);
  $effect(() => {
    get<{ following: boolean }>(path).then((r) => (following = r.following)).catch((e) => toast(message(e), false));
  });
  async function toggle() {
    busy = true;
    try {
      // the browser only asks on a click, so before anything that takes a while
      let here: PushState = following ? 'none' : await pushState().catch(() => 'none' as const);
      if (here === 'off') here = await pushOn().catch(() => 'off' as const);
      await api(following ? 'DELETE' : 'PUT', path);
      following = !following;
      if (following) toast(here === 'on' ? `This device gets a message when a new episode of ${title} is ready.`
        : `You follow ${title}. Messages are off on this device${here === 'https' ? ': they need an https address' : here === 'blocked' ? ': the browser blocks them' : ''}. Devices where you turned them on get one.`);
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if following !== undefined}
  <IconButton labelled icon={following ? icons.followOn : icons.follow} on={following} {busy} onclick={toggle} text={following ? 'Following' : 'Follow'}
    label={following ? `Stop messages about new episodes of ${title}` : `Get a message when a new episode of ${title} is ready`} />
{/if}
