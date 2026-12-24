<script lang="ts">
  import type { Snippet } from 'svelte';
  import type { Fact } from '../../lib/media';

  // MEDIA-03/11: artwork across the page with a title on it. Always dark, whatever the theme: the text lies on a picture.
  let { art, poster, title, heading = 'h1', facts, children }: { art: string | null; poster: string | null; title: string; heading?: 'h1' | 'h2'; facts: Fact[]; children: Snippet } = $props();
  let noArt = $state(false);
  let noPoster = $state(false);
</script>

<section class="hero" aria-label={title}>
  {#if art && !noArt}<img class="art" src={art} alt="" onerror={() => (noArt = true)} />{/if}
  <div class="on">
    {#if poster && !noPoster}<img class="poster" src={poster} alt="" onerror={() => (noPoster = true)} />{/if}
    <div class="about">
      <svelte:element this={heading} class="name">{title}</svelte:element>
      {#if facts.length}<p class="facts">{#each facts as f, i (i)}<span>{#if Array.isArray(f)}{#each f as l, n (l.text)}{n ? ', ' : ''}<a href={l.href}>{l.text}</a>{/each}{:else}{f}{/if}</span>{/each}</p>{/if}
      {@render children()}
    </div>
  </div>
</section>

<style>
  .hero { --text: #fff; --muted: #c3cad3; --accent: #4f9cf9; --accent-text: #0b1220; --panel: rgb(24 29 36 / 0.85); --panel-2: rgb(40 47 57 / 0.8); --border: rgb(255 255 255 / 0.22);
    --hover: rgb(255 255 255 / 0.14); --good: #56d364; color-scheme: dark; color: var(--text); background: #14181d;
    position: relative; isolation: isolate; overflow: hidden; display: flex; align-items: flex-end; min-height: min(34rem, 62vh); margin: 0 -1.5rem 1.5rem; padding: 6rem 1.5rem 2rem; }
  .art { position: absolute; z-index: -2; inset: 0; width: 100%; height: 100%; object-fit: cover; object-position: center 25%; }
  .hero::before { content: ''; position: absolute; z-index: -1; inset: 0;
    background: linear-gradient(to right, rgb(10 13 17 / 0.85), rgb(10 13 17 / 0.55) 55%, rgb(10 13 17 / 0.15)), linear-gradient(to top, rgb(10 13 17 / 0.9), transparent 65%); }
  .on { display: flex; align-items: flex-end; gap: 1.75rem; min-width: 0; width: 100%; }
  .poster { flex: none; width: 12rem; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); box-shadow: 0 8px 30px rgb(0 0 0 / 0.5); }
  .about { min-width: 0; max-width: 60rem; }
  .name { margin: 0 0 0.4rem; font-size: clamp(1.7rem, 4vw, 2.8rem); line-height: 1.1; overflow-wrap: anywhere; }
  .facts { display: flex; flex-wrap: wrap; gap: 0.15rem 0; margin: 0; color: var(--muted); }
  .facts a { color: inherit; }
  .facts span:not(:last-child)::after { content: '·'; margin: 0 0.5rem; }
  @media (max-width: 768px) {
    .hero { min-height: 70vh; margin-inline: -1rem; padding: 6rem 1rem 1.5rem; }
    .hero::before { background: linear-gradient(to top, rgb(10 13 17 / 0.95) 25%, rgb(10 13 17 / 0.6) 60%, rgb(10 13 17 / 0.1)); }
    .poster { display: none; }
  }
</style>
