<script lang="ts">
  import { get, message, post } from '../../lib/api';
  import { toast } from '../../lib/toast.svelte';

  // MEDIA-83: asks others with an account to come: they get a message that opens the room. Those who are in it, or may not see what plays, aren't listed.
  let { what, code }: { what: 'pick' | 'watch' | 'listen'; code: string } = $props();
  const path = $derived(`/api/media/invite/${what}/${code}`);
  let others = $state.raw<{ id: number; username: string }[]>([]);
  let asked = $state<number[]>([]);
  $effect(() => void get<typeof others>(path).then((r) => (others = r)).catch(() => {})); // the link is still there
  async function invite(id: number) {
    asked.push(id);
    try {
      await post(path, { users: [id] });
    } catch (e) {
      asked = asked.filter((a) => a !== id);
      toast(message(e), false);
    }
  }
</script>

{#each others as o (o.id)}
  <button type="button" disabled={asked.includes(o.id)} onclick={() => invite(o.id)}>{asked.includes(o.id) ? `Invited ${o.username}` : `Invite ${o.username}`}</button>
{/each}
