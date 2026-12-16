<script lang="ts">
  import type { Tone } from '../lib/library';

  // LIB-07: one gallery tile: cover art (or the title on a blank card when there is none), the title and a line under it.
  let {
    href,
    src,
    title,
    subtitle = '',
    detail = '',
    badge = null,
    corner = '',
    square = false,
    have = null,
    total = null,
  }: {
    href: string; src: string | null; title: string; subtitle?: string; detail?: string; badge?: [string, Tone] | null; corner?: string;
    square?: boolean; have?: number | null; total?: number | null;
  } = $props();

  let failed = $state(false);
</script>

<a class="tile" {href}>
  <span class="art" class:square>
    {#if src && !failed}
      <img {src} alt="" loading="lazy" onerror={() => (failed = true)} />
    {:else}
      <span class="blank">{title}</span>
    {/if}
    {#if badge}<span class="badge {badge[1]} on-art">{badge[0]}</span>{/if}
    {#if corner}<span class="badge muted corner">{corner}</span>{/if}
  </span>
  {#if total}
    <span class="bar good thin" role="meter" aria-label={`${title}: ${have} of ${total}`} aria-valuemin="0" aria-valuemax={total}
      aria-valuenow={have}><span style:width={`${Math.round((100 * (have ?? 0)) / total)}%`}></span></span>
  {/if}
  <span class="name">{title}</span>
  {#if subtitle}<span class="muted small">{subtitle}</span>{/if}
  {#if detail}<span class="muted small">{detail}</span>{/if}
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
  .corner { position: absolute; bottom: 0.4rem; right: 0.4rem; background: var(--panel); }
  .thin { height: 0.35rem; margin: 0.2rem 0 0; }
  .name { font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
</style>
