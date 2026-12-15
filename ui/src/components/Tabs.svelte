<script lang="ts" generics="T extends string">
  // A tab strip (WAI-ARIA tabs: arrow keys move between tabs). Panels use id `{prefix}panel-{id}` and aria-labelledby
  // `{prefix}tab-{id}`; `prefix` keeps ids unique when a page has more than one strip.
  // `counts` shows a number pill on a tab while it is above zero; `alerts` turns a tab's pill red; `icons` puts an
  // icon (lib/icons.ts) before a tab's text.
  let { tabs, active = $bindable(), label, flagged = [], prefix = '', counts = {}, alerts = [], icons = {} }:
    { tabs: readonly (readonly [T, string])[]; active: T; label: string; flagged?: T[]; prefix?: string; counts?: Partial<Record<T, number>>; alerts?: T[];
      icons?: Partial<Record<T, string>> } = $props();

  // MOB-22: a strip wider than its box scrolls with no scrollbar, so the clipped edge fades out to show there's more
  let strip: HTMLDivElement;
  let fadeStart = $state(false);
  let fadeEnd = $state(false);
  function edges() {
    fadeStart = strip.scrollLeft > 1;
    fadeEnd = strip.scrollLeft + strip.clientWidth < strip.scrollWidth - 1;
  }
  $effect(() => {
    const ro = new ResizeObserver(edges);
    tabs; // re-observe when the tabs change
    edges();
    ro.observe(strip);
    for (const tab of strip.children) ro.observe(tab); // a tab can grow (fonts, counts) while the strip keeps its size
    return () => ro.disconnect();
  });

  function key(e: KeyboardEvent) {
    const step = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0;
    if (!step) return;
    const i = tabs.findIndex(([id]) => id === active);
    active = tabs[(i + step + tabs.length) % tabs.length][0];
    document.getElementById(`${prefix}tab-${active}`)?.focus();
  }
</script>

<div class="tabs" class:fade-start={fadeStart} class:fade-end={fadeEnd} bind:this={strip} onscroll={edges} role="tablist" aria-label={label}>
  {#each tabs as [id, text] (id)}
    <button type="button" role="tab" id={`${prefix}tab-${id}`} aria-controls={`${prefix}panel-${id}`} aria-selected={active === id}
      tabindex={active === id ? 0 : -1} onclick={() => (active = id)} onkeydown={key}>
      {#if icons[id]}<span class="icon tab-icon" aria-hidden="true" style:mask-image={`url("${icons[id]}")`}></span>{/if}{text}{#if flagged.includes(id)}<span class="flag" title="Has errors" aria-label="(has errors)">•</span>{/if}{#if counts[id]}<span class="count" class:alert={alerts.includes(id)} aria-label={alerts.includes(id) ? `(${counts[id]}, with failures)` : `(${counts[id]})`}>{counts[id]}</span>{/if}
    </button>
  {/each}
</div>

<style>
  .tab-icon { margin-right: 0.4rem; vertical-align: -0.125em; }
  .flag { color: var(--error); margin-left: 0.3rem; }
  .count { margin-left: 0.4rem; padding: 0 0.4rem; border-radius: 999px; font-size: 0.72rem; line-height: 1.3rem; display: inline-block; min-width: 1.3rem; text-align: center; font-variant-numeric: tabular-nums; background: var(--accent); color: var(--accent-text); }
  .count.alert { background: var(--error); color: var(--panel); }
</style>
