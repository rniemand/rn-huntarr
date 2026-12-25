<script lang="ts">
  import { follow } from '../lib/icons';
  import { inbox } from '../lib/inbox.svelte';
  import { formatCount } from '../lib/count';
  import IconButton from './IconButton.svelte';

  // NOTIFY-23: opens the messages, and counts those not read.
  let { plain = false }: { plain?: boolean } = $props();
</script>

<span class="bell">
  <IconButton {plain} sameTab icon={follow} href="/media/messages" label={inbox.unread ? `Messages: ${formatCount(inbox.unread)} not read` : 'Messages'} />
  {#if inbox.unread}<span class="n" aria-hidden="true">{inbox.unread > 99 ? '99+' : inbox.unread}</span>{/if}
</span>

<style>
  .bell { position: relative; display: inline-flex; }
  .n { position: absolute; top: -0.15rem; right: -0.2rem; min-width: 1.05rem; padding: 0 0.25rem; border-radius: 999px; background: var(--accent); color: var(--accent-text); font-size: 0.68rem;
    font-weight: 700; line-height: 1.05rem; text-align: center; pointer-events: none; }
</style>
