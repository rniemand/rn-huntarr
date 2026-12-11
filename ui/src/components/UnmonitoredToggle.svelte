<script lang="ts">
  import { libraryPrefs } from '../lib/libraryPrefs.svelte';
</script>

<!-- LIB-10 -->
<label class="check small"><input type="checkbox" bind:checked={libraryPrefs.showUnmonitored} /> Show unmonitored</label>
