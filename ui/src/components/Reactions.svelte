<script lang="ts">
  import { untrack } from 'svelte';
  import { fresh, reactions, type Reaction } from '../lib/reactions';
  import type { Party } from '../lib/party.svelte';

  // WATCH-66: what the others, and this viewer, just sent floats up over the video.
  let { party }: { party: Party } = $props();
  let shown = $state<(Reaction & { left: number })[]>([]);
  let last = 0;
  $effect(() => {
    const some = fresh(party.heard?.state.reactions, last);
    if (!some.length) return;
    last = some.at(-1)!.id;
    untrack(() => shown.push(...some.map((r) => ({ ...r, left: 8 + ((r.id * 37) % 60) })))); // beside each other
  });
</script>

<div class="reactions" role="status">
  {#each shown as r (r.id)}
    <span class="one" style:left={`${r.left}%`} onanimationend={() => (shown = shown.filter((x) => x.id !== r.id))}><span class="what" aria-hidden="true">{reactions[r.what][0]}</span><span class="unseen">{reactions[r.what][1]}: </span><span class="name">{r.name}</span></span>
  {/each}
</div>

<style>
  .reactions { position: absolute; inset: 0; overflow: hidden; pointer-events: none; }
  .one { position: absolute; bottom: 9rem; display: grid; justify-items: center; animation: rise 4s ease-out forwards; }
  .what { font-size: 2.6rem; line-height: 1.1; }
  .unseen { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); }
  .name { padding: 0 0.5rem; border-radius: 999px; background: rgb(0 0 0 / 0.65); color: #fff; font-size: 0.8rem; }
  @keyframes rise { 0% { opacity: 0; transform: translateY(1rem) scale(0.6); } 12% { opacity: 1; transform: none; } 75% { opacity: 1; } 100% { opacity: 0; transform: translateY(-40vh); } }
  @media (prefers-reduced-motion: reduce) {
    .one { animation: stay 4s forwards !important; }
    @keyframes stay { 0%, 90% { opacity: 1; } 100% { opacity: 0; } }
  }
</style>
