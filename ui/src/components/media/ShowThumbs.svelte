<script lang="ts">
  import { get, message, put } from '../../lib/api';
  import { toast } from '../../lib/toast.svelte';

  // MEDIA-93: whether the others here see what this account gave a thumb up.
  let shown = $state<boolean>();
  let busy = $state(false);
  const failed = (e: unknown) => toast(message(e), false);
  get<{ shown: boolean }>('/api/user/thumbs').then((r) => (shown = r.shown)).catch(failed);
  async function set(to: boolean) {
    busy = true;
    try {
      await put('/api/user/thumbs', { shown: to });
      shown = to;
    } catch (e) {
      failed(e);
    } finally {
      busy = false;
    }
  }
</script>

{#if shown !== undefined}
  <label class="check"><input type="checkbox" disabled={busy} bind:checked={() => shown, (to) => void set(!!to)} /> Show the others here what I gave a thumb up</label>
{/if}
