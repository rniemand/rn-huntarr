<script lang="ts">
  import type { News } from '../lib/whatsNew';

  // UPD-03
  let { news, onopen }: { news: News[]; onopen?: () => void } = $props();
</script>

<ul>
  {#each news as n (n.title)}
    <li><strong>{n.title}</strong><span>{n.text}{#if n.link}{' '}<a href={n.link[0]} onclick={onopen}>{n.link[1]}</a>{/if}</span></li>
  {/each}
</ul>

<style>
  ul { display: grid; gap: 0.6rem; margin: 0; padding: 0; list-style: none; max-width: 75ch; }
  li { display: grid; overflow-wrap: anywhere; }
</style>
