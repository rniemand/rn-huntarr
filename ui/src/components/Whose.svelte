<script lang="ts">
  import { sharingText } from '../lib/sharing';
  import Who from './Who.svelte';

  // USERS-44, MEDIA-91: beside a list's or playlist's name: whose it is, or whom it is shared with. Nothing for one of your own.
  let { of }: { of: Parameters<typeof sharingText>[0] } = $props();
  const text = $derived(sharingText(of));
</script>

{#if text}{' '}<span class="muted small whose">{#if of.owner}<Who bare name={of.owner} />{' '}{/if}{text}</span>{/if}

<style>
  .whose { white-space: nowrap; }
</style>
