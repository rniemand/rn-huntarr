<script lang="ts">
  import type { Party } from '../lib/party.svelte';
  import { linkTo } from '../lib/together';
  import { copyText } from '../lib/toast.svelte';
  import Who from './Who.svelte';
  import InvitePeople from './media/InvitePeople.svelte';

  // WATCH-45: in the player's menu
  let { party, onstart, onleave }: { party: Party | null; onstart: () => void; onleave: () => void } = $props();
  const room = $derived(party?.heard?.state);
</script>

{#if party}
  {#each room?.members ?? [] as m, i (i)}<p><Who name={m.name} />{#if m.waiting}<span class="muted"> loading…</span>{/if}</p>{/each}
  <button type="button" disabled={!room} onclick={() => room && void copyText(location.origin + linkTo(room), 'Copied the link. Who opens it, signed in here, joins you.')} {@attach (b) => b.focus()}>Copy the link to join</button>
  {#if room}<InvitePeople what="watch" code={room.code} />{/if}
  <button type="button" onclick={onleave}>Stop watching together</button>
{:else}
  <p class="muted">Everyone who joins plays this in step: pausing, seeking and the next episode go for all. The others find it on My Media, or by a link.</p>
  <button type="button" onclick={onstart} {@attach (b) => b.focus()}>Watch together</button>
{/if}

<style>
  p { margin: 0; padding: 0.4rem 0.75rem; overflow-wrap: anywhere; }
</style>
