<script lang="ts">
  import { message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { listening } from '../lib/listen.svelte';
  import { carryOn, type Snapshot } from '../lib/player.svelte';
  import { elsewhere, take, type Elsewhere, type GivenVideo } from '../lib/players.svelte';
  import { poller } from '../lib/poll';
  import { navigate } from '../lib/router.svelte';
  import { clock } from '../lib/scrub.svelte';
  import { toast } from '../lib/toast.svelte';
  import IconButton from './IconButton.svelte';

  // PLAY-49: what plays on this account's other devices, to go on with here.
  let list = $state.raw<Elsewhere[]>([]);
  let busy = $state('');
  $effect(() => poller(() => elsewhere().then((r) => (list = r)), 10_000).start());
  async function here(p: Elsewhere) {
    busy = p.id;
    try {
      if (p.kind === 'video') {
        const v = await take<GivenVideo>(p);
        navigate(`/watch/${v.app}/${v.instance}/${v.item}?at=${Math.floor(v.position)}${v.list ? `&list=${v.list}` : ''}`);
      } else {
        const queue = await take<Snapshot>(p);
        listening.leave();
        carryOn(queue);
      }
      list = list.filter((x) => x.id !== p.id);
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = '';
    }
  }
</script>

{#each list as p (p.id)}
  <p><span><strong>{[p.title, p.detail].filter(Boolean).join(' · ')}</strong> {p.paused ? 'is paused' : 'plays'} on {p.device}, at {clock(p.position)}</span>
    <IconButton labelled icon={icons.devices} busy={busy === p.id} disabled={busy !== ''} onclick={() => here(p)} text="Carry on here" label={`Carry on here with ${p.title}; it stops on ${p.device}`} /></p>
{/each}

<style>
  p { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.5rem 1rem; margin: 0 0 1rem; padding: 0.6rem 1rem; border: 1px solid var(--border); border-radius: var(--radius-sm); background: var(--panel); overflow-wrap: anywhere; }
  span { min-width: 0; }
</style>
