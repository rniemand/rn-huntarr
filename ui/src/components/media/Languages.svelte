<script lang="ts">
  import { spokenText, type Spoken } from '../../lib/spoken';

  // MEDIA-63: what it can be heard and read in.
  let { of }: { of: Partial<Record<keyof Spoken, string[] | null>> | null } = $props();
  const text = $derived(spokenText(of));
</script>

{#if text.short}<p class="muted small" title={text.whole === text.short ? undefined : text.whole}>{text.short}</p>{/if}

<style>
  p { margin: 0.4rem 0 0; }
</style>
