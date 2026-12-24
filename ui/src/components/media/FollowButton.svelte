<script lang="ts">
  import { api, get, message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { pushOn, pushState, type PushState } from '../../lib/push';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';

  // NOTIFY-17: a message on this user's devices when a new episode is ready.
  // NOTIFY-19: music: an artist, and new albums. NOTIFY-20: movie: one that isn't here yet, told of once
  let { id, itemId, title, music = false, movie = false }: { id: string; itemId: string; title: string; music?: boolean; movie?: boolean } = $props();
  const news = $derived(movie ? title : music ? `a new album by ${title}` : `a new episode of ${title}`);
  const path = $derived(`/api/media/${id}/follow/${itemId}`);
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
      if (following) toast(here === 'on' ? `This device gets a message when ${news} is ready.`
        : `${movie ? `You wait for ${title}` : `You follow ${title}`}. Messages are off on this device${here === 'https' ? ': they need an https address' : here === 'blocked' ? ': the browser blocks them' : ''}. Devices where you turned them on get one.`);
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if following !== undefined}
  <IconButton labelled icon={following ? icons.followOn : icons.follow} on={following} {busy} onclick={toggle} text={movie ? (following ? 'You get a message' : 'Tell me when it\'s here') : following ? 'Following' : 'Follow'}
    label={following && movie ? `No message when ${title} is ready` : following ? `Stop messages about new ${music ? 'albums by' : 'episodes of'} ${title}` : `Get a message when ${news} is ready`} />
{/if}
