<script lang="ts" generics="T extends string">
  // A tab strip (WAI-ARIA tabs: arrow keys move between tabs). Panels use id `{prefix}panel-{id}` and aria-labelledby
  // `{prefix}tab-{id}`; `prefix` keeps ids unique when a page has more than one strip.
  // `counts` shows a number pill on a tab while it is above zero.
  let { tabs, active = $bindable(), label, flagged = [], prefix = '', counts = {} }:
    { tabs: readonly (readonly [T, string])[]; active: T; label: string; flagged?: T[]; prefix?: string; counts?: Partial<Record<T, number>> } = $props();

  function key(e: KeyboardEvent) {
    const step = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0;
    if (!step) return;
    const i = tabs.findIndex(([id]) => id === active);
    active = tabs[(i + step + tabs.length) % tabs.length][0];
    document.getElementById(`${prefix}tab-${active}`)?.focus();
  }
</script>

<div class="tabs" role="tablist" aria-label={label}>
  {#each tabs as [id, text] (id)}
    <button type="button" role="tab" id={`${prefix}tab-${id}`} aria-controls={`${prefix}panel-${id}`} aria-selected={active === id}
      tabindex={active === id ? 0 : -1} onclick={() => (active = id)} onkeydown={key}>
      {text}{#if flagged.includes(id)}<span class="flag" title="Has errors" aria-label="(has errors)">•</span>{/if}{#if counts[id]}<span class="count" aria-label={`(${counts[id]})`}>{counts[id]}</span>{/if}
    </button>
  {/each}
</div>

<style>
  .flag { color: var(--error); margin-left: 0.3rem; }
  .count { margin-left: 0.4rem; padding: 0 0.4rem; border-radius: 999px; font-size: 0.72rem; line-height: 1.3rem; display: inline-block; min-width: 1.3rem; text-align: center; font-variant-numeric: tabular-nums; background: var(--accent); color: var(--accent-text); }
</style>
