<script lang="ts">
  import { message, post } from '../../lib/api';
  import { toast } from '../../lib/toast.svelte';

  // USERS-40: this account's screen time is over, or nearly (USERS-41): an admin can give more for today.
  let { asked, primary = false, early = false }: { asked: boolean; primary?: boolean; early?: boolean } = $props();
  let sent = $state(false);
  let busy = $state(false);
  async function ask() {
    busy = true;
    try {
      await post('/api/media/screen-time/ask');
      sent = true;
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if asked || sent}<span role="status">You asked for more.{early ? '' : ' When you get it, you can go on.'}</span>{:else}<button type="button" class:primary disabled={busy} onclick={ask}>Ask for more</button>{/if}
