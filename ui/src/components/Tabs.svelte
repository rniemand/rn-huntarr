<script lang="ts" generics="T extends string">
  // A tab strip (WAI-ARIA tabs: arrow keys move between tabs). Panels use id `{prefix}panel-{id}` and aria-labelledby
  // `{prefix}tab-{id}`; `prefix` keeps ids unique when a page has more than one strip.
  let { tabs, active = $bindable(), label, flagged = [], prefix = '' }:
    { tabs: readonly (readonly [T, string])[]; active: T; label: string; flagged?: T[]; prefix?: string } = $props();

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
      {text}{#if flagged.includes(id)}<span class="flag" title="Has errors" aria-label="(has errors)">•</span>{/if}
    </button>
  {/each}
</div>

<style>
  .flag { color: var(--error); margin-left: 0.3rem; }
</style>
