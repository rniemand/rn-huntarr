<script lang="ts">
  import { tip } from '../lib/tooltip';

  // An icon-only button (or a link when href is set, in a new tab unless sameTab); label is both the tooltip and the accessible name.
  // `plain` drops the border and background, for per-item actions in tables.
  let {
    icon,
    label,
    onclick,
    href,
    disabled = false,
    tone = '',
    sameTab = false,
    plain = false,
  }: { icon: string; label: string; onclick?: () => void; href?: string; disabled?: boolean; tone?: '' | 'primary' | 'danger'; sameTab?: boolean; plain?: boolean } = $props();
</script>

{#if href}
  <a class="icon-btn" class:plain {href} target={sameTab ? undefined : '_blank'} rel={sameTab ? undefined : 'noopener noreferrer'} aria-label={label} use:tip={label}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>
  </a>
{:else}
  <button type="button" class="icon-btn {tone}" class:plain {disabled} {onclick} aria-label={label} use:tip={label}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>
  </button>
{/if}
