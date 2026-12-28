<script lang="ts">
  import { accounts, needAccounts } from '../lib/accounts.svelte';
  import { session } from '../lib/session.svelte';
  import type { Share } from '../lib/sharing';
  import Who from './Who.svelte';

  // MEDIA-91: who sees a list or a playlist. can: what else they can do with it.
  let { share = $bindable(), can }: { share: Share; can: string } = $props();
  needAccounts();
  const others = $derived((accounts.list ?? []).filter((a) => a.username !== session.username));
  const id = $props.id();
</script>

<fieldset>
  <legend>Who sees it</legend>
  <label class="check"><input type="radio" name={id} value="me" bind:group={share.to} /> Only me</label>
  <label class="check"><input type="radio" name={id} value="all" bind:group={share.to} /> Everyone with an account</label>
  {#if others.length}
    <label class="check"><input type="radio" name={id} value="some" bind:group={share.to} /> People I choose</label>
    {#if share.to === 'some'}<div class="people">{#each others as o (o.id)}<label class="check"><input type="checkbox" value={o.id} bind:group={share.users} /> <Who name={o.username} /></label>{/each}</div>{/if}
  {/if}
  {#if share.to !== 'me'}<p class="muted small">They can also {can}.</p>{/if}
</fieldset>

<style>
  fieldset { border: 0; margin: 0; padding: 0; display: grid; gap: 0.4rem; }
  legend { margin-bottom: 0.4rem; font-weight: 600; }
  .people { display: grid; gap: 0.4rem; padding-left: 1.75rem; max-height: 30vh; overflow-y: auto; }
  p { margin: 0; }
</style>
