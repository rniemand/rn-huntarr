<script lang="ts">
  import { untrack } from 'svelte';
  import { message, post } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { kindsOf, loadProblems } from '../../lib/problems.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';

  // PROB-01: tells the admin what is wrong with a movie, an episode, or a song or album (music, PROB-09). plain: an episode's small button. PROB-07: the player opens it itself (bare), with what is known filled in.
  let { id, itemId, title, plain = false, bare = false, open = $bindable(false), music, first = music ? 'broken' : 'subtitles', about = '' }: { id: string; itemId: string | number; title: string; plain?: boolean;
    music?: 'song' | 'album'; bare?: boolean; open?: boolean; first?: string; about?: string } = $props();
  let kind = $state('subtitles');
  let note = $state('');
  let busy = $state(false);
  $effect(() => { if (open) untrack(() => ([kind, note] = [first, about])); });
  async function send(e: SubmitEvent) {
    e.preventDefault();
    busy = true;
    try {
      await post(`/api/media/${id}/problems/${itemId}${music === 'album' ? '?album=true' : ''}`, { kind, note });
      open = false;
      toast(`Reported ${title}. You hear when it is solved.`);
      loadProblems().catch(() => {});
    } catch (err) {
      toast(message(err), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if !bare}<IconButton {plain} labelled={!plain} icon={icons.report} label={`Report a problem with ${title}`} text={plain ? '' : 'Report a problem'} onclick={() => (open = true)} />{/if}
<Modal bind:open title={`Problem with ${title}`}>
  <form onsubmit={send}>
    <fieldset>
      <legend>What is wrong?</legend>
      {#each kindsOf(!!music) as [value, label] (value)}<label class="check"><input type="radio" name="kind" {value} bind:group={kind} /> {label}</label>{/each}
    </fieldset>
    <label>{kind === 'other' ? 'Say what is wrong' : 'More about it (you can leave it out)'}<textarea bind:value={note} maxlength="500" rows="2" required={kind === 'other'} placeholder={music ? 'It stops after a minute' : 'From about 40 minutes in'}></textarea></label>
    <div class="buttons"><button type="button" onclick={() => (open = false)}>Cancel</button> <button class="primary" disabled={busy}>{busy ? 'Sending…' : 'Report'}</button></div>
  </form>
</Modal>

<style>
  fieldset { display: grid; gap: 0.5rem; border: 0; margin: 0; padding: 0; }
  legend { margin-bottom: 0.5rem; }
  label:not(.check) { display: flex; flex-direction: column; gap: 0.2rem; }
  .buttons { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 0.5rem; }
</style>
