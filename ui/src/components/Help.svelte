<script lang="ts">
  // A "?" marker with help text (UI-02: every field has a tooltip). MOB-06: a toggle, so it works by tap as well as by
  // mouse hover: a tap, click or Enter opens it, and a second one, Escape or a tap elsewhere closes it. The popup is
  // moved sideways to stay on screen.
  let { text }: { text: string } = $props();
  let hover = $state(false);
  let pinned = $state(false);
  let button: HTMLButtonElement;
  let pop = $state<HTMLSpanElement>();
  const open = $derived(hover || pinned);

  $effect(() => {
    if (!open || !pop) return;
    pop.style.marginLeft = '0px';
    const r = pop.getBoundingClientRect();
    const edge = 8;
    pop.style.marginLeft = `${r.left < edge ? edge - r.left : r.right > innerWidth - edge ? innerWidth - edge - r.right : 0}px`;
  });

  function outside(e: PointerEvent) {
    if (pinned && !button.contains(e.target as Node)) pinned = false;
  }
</script>

<svelte:window onpointerdown={outside} onkeydown={(e) => e.key === 'Escape' && (pinned = false)} />

<button type="button" class="help" aria-label={text} aria-expanded={open} bind:this={button}
  onclick={(e) => { e.preventDefault(); pinned = !pinned; hover = false; }}
  onpointerenter={(e) => e.pointerType === 'mouse' && (hover = true)}
  onpointerleave={(e) => e.pointerType === 'mouse' && (hover = false)}>?{#if open}<span class="help-pop" role="tooltip" bind:this={pop}>{text}</span>{/if}</button>
