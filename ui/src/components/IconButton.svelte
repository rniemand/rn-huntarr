<script lang="ts">
  import { tip } from '../lib/tooltip';

  // An icon-only button (or a link when href is set, in a new tab unless sameTab); label is both the tooltip and the accessible name.
  // `plain` drops the border and background, for per-item actions in tables. `text`: a short label shown beside the icon
  // on narrow screens (MOB-05), where there is no hover tooltip. `busy` (UI-15): a spinner in place of the icon, and disabled,
  // while the action it started is in flight; a link stays one. `labelled` (UI-56): `text` shows at every width, for a page's main actions; `on` marks one that is switched on.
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
    busy = false,
    labelled = false,
    on = false,
  }: { icon: string; label: string; text?: string; onclick?: (e: MouseEvent) => void; href?: string; disabled?: boolean; tone?: '' | 'primary' | 'danger' | 'warn'; sameTab?: boolean; plain?: boolean; busy?: boolean; labelled?: boolean; on?: boolean } = $props();
</script>

{#if href}
  <a class="icon-btn {tone}" class:plain class:labelled {href} target={sameTab ? undefined : '_blank'} rel={sameTab ? undefined : 'noopener noreferrer'} aria-label={label} use:tip={label}>
    {#if busy}<span class="spinner" aria-hidden="true"></span>{:else}<span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{/if}{#if text}<span class="icon-text" aria-hidden="true">{text}</span>{/if}
  </a>
{:else}
  <button type="button" class="icon-btn {tone}" class:plain class:labelled class:on disabled={disabled || busy} aria-busy={busy || undefined} {onclick} aria-label={label} use:tip={label}>
    {#if busy}<span class="spinner" aria-hidden="true"></span>{:else}<span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{/if}{#if text}<span class="icon-text" aria-hidden="true">{text}</span>{/if}
  </button>
{/if}
