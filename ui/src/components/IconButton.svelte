<script lang="ts">
  import { tip } from '../lib/tooltip';

  // An icon-only button (or a new-tab link when href is set); label is both the tooltip and the accessible name.
  let {
    icon,
    label,
    onclick,
    href,
    disabled = false,
    tone = '',
  }: { icon: string; label: string; onclick?: () => void; href?: string; disabled?: boolean; tone?: '' | 'primary' | 'danger' } = $props();
</script>

{#if href}
  <a class="icon-btn" {href} target="_blank" rel="noopener noreferrer" aria-label={label} use:tip={label}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>
  </a>
{:else}
  <button type="button" class="icon-btn {tone}" {disabled} {onclick} aria-label={label} use:tip={label}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>
  </button>
{/if}
