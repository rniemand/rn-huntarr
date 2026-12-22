<script lang="ts">
  // MEDIA-15: an episode's own picture over the show's artwork, which stays until it's made, or if it can't be.
  let { src, art, onmissing }: { src?: string | null; art: string | null; onmissing?: () => void } = $props();
  // by address, as the same card can turn to another episode
  let noArt = $state(''), ready = $state(''), failed = $state('');
</script>

{#if art && noArt !== art}<img src={art} alt="" loading="lazy" onerror={() => { noArt = art; onmissing?.(); }} />{/if}
{#if src && failed !== src}<img class="own" class:ready={ready === src} {src} alt="" loading="lazy" onload={() => (ready = src)} onerror={() => (failed = src)} />{/if}

<style>
  img { position: absolute; inset: 0; display: block; width: 100%; height: 100%; object-fit: cover; }
  .own { opacity: 0; transition: opacity 0.2s ease; }
  .own.ready { opacity: 1; }
  @media (prefers-reduced-motion: reduce) { .own { transition: none; } }
</style>
