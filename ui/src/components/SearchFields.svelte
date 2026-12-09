<script lang="ts">
  import type { Field, SearchSettings } from '../lib/settings';
  import Help from './Help.svelte';

  let {
    fields,
    value = $bindable(),
    errors = {},
    idPrefix,
  }: { fields: Field[]; value: SearchSettings; errors?: Record<string, string[]>; idPrefix: string } = $props();
</script>

<div class="fields">
  {#each fields as f (f.key)}
    {@const id = `${idPrefix}-${f.key}`}
    <div class="field" class:wide={f.type === 'bool'}>
      {#if f.type === 'bool'}
        <label class="check" for={id}>
          <input {id} type="checkbox" bind:checked={value[f.key] as boolean} />
          <span>{f.label}</span>
          <Help text={f.help} />
        </label>
      {:else}
        <label for={id}>
          <span>{f.label} <Help text={f.help} /></span>
          {#if f.type === 'select'}
            <select {id} bind:value={value[f.key]}>
              {#each f.options as [v, label] (v)}<option value={v}>{label}</option>{/each}
            </select>
          {:else}
            <input {id} type="number" min={f.min} max={f.max} step="1" bind:value={value[f.key]}
              placeholder={f.nullable ? 'Inherit' : ''} />
          {/if}
        </label>
      {/if}
      {#if errors[f.key]}<p class="error small">{errors[f.key][0]}</p>{/if}
    </div>
  {/each}
</div>
