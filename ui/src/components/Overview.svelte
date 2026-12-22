<script lang="ts">
  // UI-57: a show's or movie's description, cut to four lines with Show more when it's longer.
  let { text }: { text: string } = $props();
  const id = $props.id();
  let el = $state<HTMLElement>();
  let height = $state(0); // changes with the width, so a resize measures again
  let long = $state(false);
  let openText = $state<string | null>(null); // the text opened, so the next movie starts closed
  const open = $derived(openText === text);
  $effect(() => {
    void [text, height];
    if (el && !open) long = el.scrollHeight > el.clientHeight + 1; // height itself is still the open one right after closing
  });
</script>

<div class="overview">
  <p {id} class:clamp={!open} bind:this={el} bind:clientHeight={height}>{text}</p>
  {#if long}
    <button type="button" class="link" aria-expanded={open} aria-controls={id} onclick={() => (openText = open ? null : text)}>{open ? 'Show less' : 'Show more'}</button>
  {/if}
</div>

<style>
  .overview { margin: 1rem 0; }
  p { margin: 0; }
  .clamp { display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 4; line-clamp: 4; overflow: hidden; }
  button { margin-top: 0.25rem; }
</style>
