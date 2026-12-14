<script lang="ts">
  import ConnectionForm from '../components/ConnectionForm.svelte';
</script>

<div class="page-head"><h1>Prowlarr</h1></div>

<ConnectionForm slug="prowlarr" name="Prowlarr" placeholder="http://host:9696"
  keyHelp="Found in Prowlarr under Settings → General → Security." />
