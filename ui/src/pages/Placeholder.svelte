<script lang="ts">
  let { title, missing = false }: { title: string; missing?: boolean } = $props();
</script>

<h1>{title}</h1>
<p class="muted">{missing ? 'There is no page here.' : 'Coming in a later version.'}</p>
