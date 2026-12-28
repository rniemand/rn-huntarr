<script lang="ts">
  import { keepAwake } from '../lib/awake';
  import { player } from '../lib/player.svelte';
  import type { LyricLine } from '../lib/lyrics.svelte';

  // LYR-02: lyrics that follow the song: the current line is highlighted and kept in the middle; a line seeks to itself.
  // Unsynced lyrics are plain text to scroll. Also runs in the pop-out window, so it only touches its own elements.
  let { lines, time, seek }: { lines: LyricLine[]; time: number; seek: (t: number) => void } = $props();
  let box = $state<HTMLElement>();
  let heldUntil = 0; // scrolled by hand: leave it there for a moment

  const synced = $derived(lines[0]?.time != null);
  // A little early: <audio> reports its time only about four times a second.
  const active = $derived(synced ? lines.filter((l) => l.time! <= time + 0.2).length - 1 : -1);
  const hold = () => (heldUntil = Date.now() + 4000);

  $effect(() => (player.paused ? undefined : keepAwake())); // LYR-06
  $effect(() => {
    const line = box?.children[Math.max(0, active)] as HTMLElement | undefined;
    if (!box || !synced || !line || Date.now() < heldUntil) return;
    box.scrollTo({ top: line.offsetTop - (box.clientHeight - line.offsetHeight) / 2,
      behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth' });
  });
</script>

<div class="lyrics" class:synced bind:this={box} role="region" aria-label="Lyrics" onwheel={hold} ontouchmove={hold}>
  {#each lines as line, i}
    {#if synced}
      <button type="button" class:active={i === active} class:past={i < active} aria-current={i === active || undefined}
        onclick={() => { heldUntil = 0; seek(line.time!); }}>{line.text || '♪'}</button>
    {:else}
      <p>{line.text || '\u00a0'}</p>
    {/if}
  {/each}
</div>

<style>
  .lyrics { position: relative; min-height: 0; overflow-y: auto; overscroll-behavior: contain; scrollbar-width: thin; padding: 0.5rem; font-size: 1.15rem; line-height: 1.35; }
  .synced { mask-image: linear-gradient(transparent, #000 12%, #000 88%, transparent); }
  .synced::before, .synced::after { content: ''; display: block; height: 45%; } /* room to centre the first and last lines */
  button { display: block; width: 100%; min-height: 0; padding: 0.35rem 0; border: none; background: none; color: var(--muted); font: inherit; font-weight: 700;
    text-align: inherit; white-space: normal; transition: color var(--ease); }
  button.past { opacity: 0.6; }
  button:hover, button.active { border: none; background: none; color: var(--text); opacity: 1; }
  p { margin: 0; padding: 0.1rem 0; }
</style>
