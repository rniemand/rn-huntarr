<script lang="ts">
  import type { Tone } from '../lib/library';
  import type { Progress } from '../lib/watch';
  import * as icons from '../lib/icons';
  import WatchMark from './WatchMark.svelte';
  import { formatCount } from '../lib/count';

  // LIB-07: one gallery tile: cover art (or the title on a blank card when there is none), the title and a line under it.
  let {
    href,
    src,
    title,
    subtitle = '',
    detail = '',
    status = null,
    text = '',
    badge = null,
    corner = '',
    cornerTitle = undefined,
    size = '',
    favorite = false,
    check = '',
    square = false,
    have = null,
    total = null,
    progress = undefined,
    left = 0,
    onpick = undefined,
    picked = false,
  }: {
    href: string; src: string | null; title: string; subtitle?: string; detail?: string; badge?: [string, Tone] | null; corner?: string; cornerTitle?: string;
    status?: [string, Tone] | null; text?: string; // LIB-54: a badge and a few lines of text under the title
    favorite?: boolean; // LIB-34: a heart at the top left
    check?: string; // ENC-14: a green tick at the top left, with this as its label
    size?: string; // LIB-33: a badge at the bottom right (the corner badge moves to the left)
    square?: boolean; have?: number | null; total?: number | null;
    progress?: Progress; left?: number; // MEDIA-09: a line for how far it's watched; a show's episodes still to watch
    onpick?: (e: MouseEvent | KeyboardEvent) => void; picked?: boolean; // LIB-68: while selecting, a click ticks the tile instead of opening it
  } = $props();

  let failed = $state(false);
  function pick(e: MouseEvent | KeyboardEvent) {
    e.preventDefault(); // stay here (and a shift-click opens no window)
    onpick?.(e);
  }
  const picking = $derived(onpick ? { role: 'checkbox', 'aria-checked': picked, 'aria-label': title, onclick: pick,
    onkeydown: (e: KeyboardEvent) => { if (e.key === ' ') pick(e); } } : {});
</script>

<a class="tile" class:picking={!!onpick} class:picked {href} {...picking}>
  <span class="art" class:square>
    {#if src && !failed}
      <img {src} alt="" loading="lazy" onerror={() => (failed = true)} />
    {:else}
      <span class="blank">{title}</span>
    {/if}
    {#if badge}<span class="badge {badge[1]} on-art">{badge[0]}</span>{/if}
    {#if corner}<span class="badge muted corner" class:left={!!size} title={cornerTitle}>{corner}</span>{/if}
    {#if size}<span class="badge muted corner">{size}</span>{/if}
    {#if left}<span class="badge on-art left-to-watch" role="img" aria-label={`${formatCount(left)} not watched`} title={`${formatCount(left)} not watched`}>{formatCount(left)}</span>{/if}
    {#if onpick}<span class="tick" class:on={picked} aria-hidden="true"></span>{:else if check}<span class="check" role="img" aria-label={check} title={check} style:mask-image={`url("${icons.inFormat}")`}></span>{/if}
    {#if progress}<span class="watching"><WatchMark {progress} /></span>{/if}
    {#if favorite && !onpick}<span class="fav" role="img" aria-label="Favourite" style:mask-image={`url("${icons.liked}")`}></span>{/if}
  </span>
  {#if total}
    <span class="bar good thin" role="meter" aria-label={`${title}: ${formatCount(have)} of ${formatCount(total)}`} aria-valuemin="0" aria-valuemax={total}
      aria-valuenow={have}><span style:width={`${Math.round((100 * (have ?? 0)) / total)}%`}></span></span>
  {/if}
  <span class="name">{title}</span>
  {#if subtitle}<span class="muted small">{subtitle}</span>{/if}
  {#if detail}<span class="muted small">{detail}</span>{/if}
  {#if status}<span class="badge {status[1]} status">{status[0]}</span>{/if}
  {#if text}<span class="muted small text" title={text}>{text}</span>{/if}
</a>

<style>
  .tile { display: flex; flex-direction: column; gap: 0.2rem; color: var(--text); text-decoration: none; min-width: 0; }
  .art { position: relative; display: block; aspect-ratio: 2 / 3; border-radius: var(--radius-sm); overflow: hidden;
    background: var(--panel-2); border: 1px solid var(--border); transition: transform 0.15s ease, border-color 0.15s ease; }
  .art.square { aspect-ratio: 1; }
  .tile:focus-visible .art { transform: translateY(-2px); border-color: var(--accent); }
  @media not ((hover: none) and (pointer: coarse)) { .tile:hover .art { transform: translateY(-2px); border-color: var(--accent); } } /* MOB-12 */
  img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .blank { display: flex; align-items: center; justify-content: center; height: 100%; padding: 0.75rem; text-align: center; color: var(--muted); }
  .on-art { position: absolute; top: 0.4rem; right: 0.4rem; background: var(--panel); }
  .watching { position: absolute; inset: auto 0 0; }
  .watching :global(progress) { max-width: none; height: 5px; margin: 0; border-radius: 0; }
  .left-to-watch { background: var(--accent); color: var(--accent-text); border-color: transparent; }
  .corner { position: absolute; bottom: 0.4rem; right: 0.4rem; background: var(--panel); }
  .corner.left { right: auto; left: 0.4rem; }
  .check { position: absolute; top: 0.45rem; left: 0.45rem; width: 1.1rem; height: 1.1rem; background: var(--good);
    mask-size: contain; mask-repeat: no-repeat; filter: drop-shadow(0 0 2px rgb(0 0 0 / 0.6)); }
  .fav { position: absolute; top: 0.45rem; left: 0.45rem; width: 1.1rem; height: 1.1rem; background: var(--error);
    mask-size: contain; mask-repeat: no-repeat; filter: drop-shadow(0 0 2px rgb(0 0 0 / 0.6)); }
  .picking { user-select: none; }
  .picked .art { border-color: var(--accent); box-shadow: 0 0 0 2px var(--accent); }
  .tick { position: absolute; top: 0.4rem; left: 0.4rem; display: grid; place-items: center; width: 1.4rem; height: 1.4rem;
    border-radius: var(--radius-sm); border: 2px solid var(--accent); background: var(--panel); color: var(--accent-text); }
  .tick.on { background: var(--accent); }
  .tick.on::after { content: '✓'; font-weight: 700; line-height: 1; }
  .thin { height: 0.35rem; margin: 0.2rem 0 0; }
  .status { align-self: flex-start; }
  .text { display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 4; line-clamp: 4; overflow: hidden; overflow-wrap: anywhere; }
  .name { font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
</style>
