<script lang="ts">
  import type { Snippet } from 'svelte';
  import Toasts from './Toasts.svelte';

  // UI-11: a static modal. Only its close button (or a Cancel in the content setting open = false) shuts it; Escape and
  // clicks outside do nothing. The content is created on each open, so forms inside start fresh.
  let { open = $bindable(false), title, wide = false, children }: { open: boolean; title: string; wide?: boolean; children: Snippet } = $props();
  const id = $props.id();
  let dialog: HTMLDialogElement;

  $effect(() => {
    if (open && !dialog.open) dialog.showModal();
    else if (!open && dialog.open) dialog.close();
  });
</script>

<dialog class="modal" class:wide bind:this={dialog} aria-labelledby={id} oncancel={(e) => e.preventDefault()}
  onkeydown={(e) => e.key === 'Escape' && e.preventDefault()}>
  <header class="modal-head">
    <h2 {id}>{title}</h2>
    <button type="button" class="close" aria-label="Close" onclick={() => (open = false)}>×</button>
  </header>
  {#if open}{@render children()}<Toasts />{/if}
</dialog>
