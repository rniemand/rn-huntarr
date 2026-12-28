<script lang="ts">
  import { ApiError, message, post, put } from '../../lib/api';
  import type { InboxMessage } from '../../lib/inbox.svelte';
  import { toast } from '../../lib/toast.svelte';
  import { watchedTogether } from '../../lib/watchedTogether';

  // MEDIA-87: marks what somebody watched with this account as watched. MEDIA-89: answers a recommendation, once.
  let { of, ondone }: { of: Pick<InboxMessage, 'id' | 'url' | 'reply'>; ondone: () => void } = $props();
  const seen = $derived(watchedTogether(of.url));
  let busy = $state(false);
  async function run(what: () => Promise<unknown>, said: string) {
    busy = true;
    try {
      await what();
      toast(said);
      ondone();
    } catch (e) {
      toast(message(e), false);
      if (e instanceof ApiError && e.status === 409) ondone(); // answered on another device
    } finally {
      busy = false;
    }
  }
  const reply = (what: 'liked' | 'done') => run(() => post(`/api/messages/${of.id}/reply`, { what }), 'They get a message with your answer.');
</script>

{#if seen}
  <span class="answer"><button type="button" class="primary" disabled={busy} onclick={() => run(async () => {
    await put(seen.path, seen.body);
    await post('/api/messages/read', { url: of.url });
  }, 'Marked as watched for you too.')}>Mark as watched</button></span>
{:else if of.reply}
  <span class="answer">
    <button type="button" disabled={busy} onclick={() => reply('liked')}>I like it</button>
    <button type="button" disabled={busy} onclick={() => reply('done')}>{of.url.startsWith('/media/music/') ? 'Listened to it' : 'Watched it'}</button>
  </span>
{/if}

<style>
  .answer { display: flex; flex-wrap: wrap; gap: 0.5rem; }
</style>
