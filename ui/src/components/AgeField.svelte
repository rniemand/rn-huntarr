<script lang="ts">
  import { ages } from '../lib/ages';

  // USERS-36: up to what age's movies and shows an account sees
  let { value = $bindable(), problem }: { value: number | null; problem?: string } = $props();
</script>

<label>Movies and shows for
  <select bind:value>
    <option value={null}>Every age: no limit</option>
    {#each ages as [age, label] (age)}<option value={age}>{label}</option>{/each}
    {#if value !== null && !ages.some(([age]) => age === value)}<option {value}>{value}</option>{/if}
  </select>
</label>
{#if problem}<p class="error small" role="alert">{problem}</p>{/if}
{#if value !== null}<p class="small muted">Others can't be found, played, downloaded or asked for. That goes too for a title without an age rating in Sonarr or Radarr. Music has no ratings, so it isn't limited.</p>{/if}
