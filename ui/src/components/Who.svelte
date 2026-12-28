<script lang="ts">
  import { accounts, needAccounts } from '../lib/accounts.svelte';
  import { look } from '../lib/looks';

  // USERS-44: an account's colour and picture, with its name unless that is there already.
  let { name, bare = false, as }: { name: string; bare?: boolean; as?: { colour: string; icon: string } } = $props();
  needAccounts();
  const shown = $derived(look(name, as ?? accounts.list?.find((a) => a.username === name)));
</script>

<span class="who"><span class="mark" aria-hidden="true" style:background={shown.colour}>{shown.text}</span>{#if !bare}<span class="name">{name}</span>{/if}</span>

<style>
  .who { display: inline-flex; align-items: center; gap: 0.4rem; min-width: 0; vertical-align: middle; }
  .mark { flex: none; display: grid; place-items: center; width: 1.6em; height: 1.6em; border-radius: 50%; color: #fff; font-weight: 600; font-size: 0.85em; line-height: 1; }
  .name { min-width: 0; overflow-wrap: anywhere; }
</style>
