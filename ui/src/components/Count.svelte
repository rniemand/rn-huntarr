<script lang="ts">
  import { formatCount } from '../lib/count';

  // UI-64: every count shown in the UI. Where only text fits (titles, labels, options, toasts), use formatCount.
  let { n }: { n: number | null | undefined } = $props();
</script>

{formatCount(n)}
