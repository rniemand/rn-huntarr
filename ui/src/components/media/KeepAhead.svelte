<script lang="ts">
  import { message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { ahead, counts, dropShow, keepShow, keptShow } from '../../lib/keepAhead.svelte';
  import { canSave, sizeText } from '../../lib/offline.svelte';
  import { estimate, sizes } from '../../lib/phoneVideos.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';

  // MEDIA-76
  let { id, itemId, title, minutes }: { id: string; itemId: string; title: string; minutes: number } = $props();
  let open = $state(false);
  const now = $derived(keptShow(id, itemId));
  let count = $state(3);
  let height = $state(sizes[0].height);
  function start() {
    [count, height, open] = [now?.count ?? 3, now?.height ?? sizes[0].height, true];
  }
  function keep(event: SubmitEvent) {
    event.preventDefault();
    keepShow(id, itemId, title, count, height);
    open = false;
    toast(`The next ${count === 1 ? 'episode' : `${count} episodes`} of ${title} will be kept on this device.`, true);
  }
  function stop() {
    dropShow(now!).catch((e) => toast(message(e), false));
    open = false;
  }
</script>

{#if canSave}
  <IconButton labelled icon={icons.toDevice} on={!!now} onclick={start} label={`Keep the next episodes of ${title} on this device`} text={now ? `Keeps the next ${now.count} here` : 'Keep the next ones here'} />
  <Modal bind:open title="Keep the next episodes here">
    <form onsubmit={keep}>
      <p class="muted">To watch without a connection. An episode you have watched makes room for the one after it. New ones are saved while RnHuntarr is open, and not on mobile data where the browser says so (iPhones don't).</p>
      <label>How many <select bind:value={count}>{#each counts as n (n)}<option value={n}>{n}</option>{/each}</select></label>
      <label>Size <select bind:value={height}>{#each sizes as s (s.height)}<option value={s.height}>{s.name} ({s.height}p)</option>{/each}</select></label>
      {#if minutes}<p class="small">They take at most {sizeText(estimate(minutes * count, sizes.find((s) => s.height === height)!.kbits))} together.</p>{/if}
      <div class="actions">
        {#if now}<button type="button" class="danger" disabled={ahead.busy} onclick={stop}>Stop, and remove them</button>{/if}
        <button type="button" onclick={() => (open = false)}>Cancel</button>
        <button class="primary">Keep</button>
      </div>
    </form>
  </Modal>
{/if}
