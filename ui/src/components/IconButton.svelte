<script lang="ts">
  import { tip } from '../lib/tooltip';

  // An icon-only button (or a link when href is set, in a new tab unless sameTab); label is both the tooltip and the accessible name.
  // `plain` drops the border and background, for per-item actions in tables. `text`: a short label shown beside the icon
  // on narrow screens (MOB-05), where there is no hover tooltip.
  let {
    icon,
    label,
    onclick,
    href,
    disabled = false,
    tone = '',
    sameTab = false,
    plain = false,
    text = '',
  }: { icon: string; label: string; text?: string; onclick?: () => void; href?: string; disabled?: boolean; tone?: '' | 'primary' | 'danger'; sameTab?: boolean; plain?: boolean } = $props();
</script>

{#if href}
  <a class="icon-btn" class:plain {href} target={sameTab ? undefined : '_blank'} rel={sameTab ? undefined : 'noopener noreferrer'} aria-label={label} use:tip={label}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{#if text}<span class="icon-text" aria-hidden="true">{text}</span>{/if}
  </a>
{:else}
  <button type="button" class="icon-btn {tone}" class:plain {disabled} {onclick} aria-label={label} use:tip={label}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{#if text}<span class="icon-text" aria-hidden="true">{text}</span>{/if}
  </button>
{/if}
