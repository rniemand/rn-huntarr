<script lang="ts">
  import { message } from '../lib/api';
  import { cast } from '../lib/cast.svelte';
  import type { ListenState } from '../lib/listen';
  import { listening, listenRooms, startListening } from '../lib/listen.svelte';
  import { player } from '../lib/player.svelte';
  import { poller } from '../lib/poll';
  import { names } from '../lib/together';
  import { copyText } from '../lib/toast.svelte';
  import InvitePeople from './media/InvitePeople.svelte';
  import Who from './Who.svelte';

  // PLAY-47: in the player's menu, and the page an invitation opens. only: the room of that invitation.
  let { only = '', onjoined }: { only?: string; onjoined?: () => void } = $props();
  let rooms = $state.raw<ListenState[] | null>(null);
  let error = $state('');
  let busy = $state(false);
  $effect(() => (listening.code ? undefined : poller(() => listenRooms().then((r) => ([rooms, error] = [r, '']), (e) => void (error = message(e))), 5000).start()));
  const shown = $derived(only ? rooms?.filter((r) => r.code === only) : rooms);
  const link = $derived(`${location.origin}/media/listen?code=${listening.code}`);
  async function start() {
    busy = true;
    await startListening();
    busy = false;
  }
</script>

{#if listening.code}
  <ul>{#each listening.members as m, i (i)}<li><Who name={m} /></li>{/each}</ul>
  <p class="muted small">You hear the same queue, in step. Whatever anyone does with it goes for all: adding songs, skipping, pausing.</p>
  <div class="buttons">
    <button type="button" onclick={() => void copyText(link, 'Copied the link. Who opens it, signed in here, can join you.')}>Copy the link to join</button>
    {#key listening.members.length}<InvitePeople what="listen" code={listening.code} />{/key}
    <button type="button" onclick={() => listening.leave()}>Stop listening together</button>
  </div>
{:else if cast.follow}
  <p>The music plays on a TV or speaker, where it can't keep step with others. Play it here first.</p>
{:else}
  {#if error}<p class="error" role="alert">{error}</p>{/if}
  {#each shown ?? [] as r (r.code)}
    <p class="room"><span><strong>{names(r.members)}</strong> {r.members.length > 1 ? 'are' : 'is'} listening to {r.title}{r.artist ? ` by ${r.artist}` : ''}</span>
      <button type="button" class="primary" onclick={() => { listening.join(r.code); onjoined?.(); }}>Join in</button></p>
  {/each}
  {#if only && rooms && !shown?.length}<p role="status">Nobody is listening there any more.</p>{/if}
  {#if !only || (rooms && !shown?.length)}
    <p class="muted">Everyone who joins hears your queue on their own device, in step, and can add songs, skip and pause for all.</p>
    {#if player.queue.length}<button type="button" class:primary={!shown?.length} disabled={busy} onclick={start}>Listen together</button>
    {:else}<p class="muted">Play some music first.</p>{/if}
  {/if}
{/if}

<style>
  ul { list-style: none; margin: 0 0 0.75rem; padding: 0; display: flex; flex-wrap: wrap; gap: 0.5rem 1rem; }
  .buttons { display: flex; flex-wrap: wrap; gap: 0.5rem; }
  .room { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.5rem 1rem; overflow-wrap: anywhere; }
</style>
