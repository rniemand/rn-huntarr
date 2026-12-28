<script lang="ts">
  import { onMount } from 'svelte';
  import { guests, guestsOn, letGuests, stopGuests } from '../lib/guests.svelte';
  import { copyText } from '../lib/toast.svelte';

  // PLAY-51: in the player's menu.
  let elsewhere = $state(false);
  let busy = $state(false);
  onMount(() => { if (guests.on) void letGuests(); else guestsOn().then((on) => (elsewhere = on), () => {}); });
  const link = $derived(guests.link);
  async function run(what: () => Promise<void>) {
    busy = true;
    await what();
    [busy, elsewhere] = [false, false];
  }
</script>

{#if guests.on}
  {#if link}
    {#if link.qr_code}<img src={link.qr_code} alt="QR code that opens the page where guests add songs" width="220" height="220" />
    {:else}<p class="error" role="alert">This address works on this computer only. Open RnHuntarr at the address other devices use, then show the code again.</p>{/if}
    <p>Guests scan this with their phone, search your music and add songs. They need no account, and what they add plays right after the current song.</p>
    <p class="muted small">Works until {new Date(link.ends).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}, for as long as this page stays open. They can see the names of all your songs and what plays, and nothing else.</p>
  {:else}<p role="status">Loading…</p>{/if}
  <div class="buttons">
    {#if link}<button type="button" onclick={() => void copyText(link.url, 'Copied the link for guests.')}>Copy the link</button>{/if}
    <button type="button" class="danger" disabled={busy} onclick={() => run(stopGuests)}>Stop</button>
  </div>
{:else}
  <p>For a party: guests scan a code with their phone, search your music and add songs to this queue. They need no account.</p>
  {#if elsewhere}<p>Guests can add songs now to what plays on another device of yours, or in another tab. Show the code here, and their songs come to this queue too.</p>{/if}
  <div class="buttons">
    <button type="button" class="primary" disabled={busy} onclick={() => run(letGuests)}>Show the code</button>
    {#if elsewhere}<button type="button" class="danger" disabled={busy} onclick={() => run(stopGuests)}>Stop it</button>{/if}
  </div>
{/if}

<style>
  img { display: block; margin: 0 auto 0.75rem; border-radius: 0.5rem; }
  .buttons { display: flex; flex-wrap: wrap; justify-content: flex-end; gap: 0.5rem; }
</style>
