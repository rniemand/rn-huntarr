<script lang="ts">
  // A "?" marker whose help text shows on hover and keyboard focus (UI-02: every field has a tooltip).
  let { text }: { text: string } = $props();
</script>

<button type="button" class="help" aria-label={text} data-help={text}>?</button>
