<script lang="ts">
  import type { HTMLInputAttributes } from 'svelte/elements';

  // AUTH-07: a password box with a button that shows what was typed.
  let { label, value = $bindable(), ...rest }: { label: string; value: string } & Pick<HTMLInputAttributes, 'autocomplete' | 'minlength'> = $props();
  const id = $props.id();
  let shown = $state(false);
</script>

<div class="password">
  <label for={id}>{label}</label>
  <div class="row">
    <input {id} type={shown ? 'text' : 'password'} bind:value autocapitalize="none" spellcheck="false" required {...rest} />
    <button type="button" aria-label={`${shown ? 'Hide' : 'Show'} ${label.toLowerCase()}`} onclick={() => (shown = !shown)}>{shown ? 'Hide' : 'Show'}</button>
  </div>
</div>

<style>
  .password { display: grid; gap: 0.35rem; }
  .row { display: flex; gap: 0.4rem; }
  .row input { flex: 1; min-width: 0; }
</style>
