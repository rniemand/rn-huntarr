<script lang="ts">
  import { api, get, message, post } from '../lib/api';
  import * as icons from '../lib/icons';
  import { copyText, toast } from '../lib/toast.svelte';
  import IconButton from './IconButton.svelte';
  import LoadError from './LoadError.svelte';
  import Modal from './Modal.svelte';

  let { mine = false }: { mine?: boolean } = $props(); // CAL-05: the account's own, with only what is its own
  const path = $derived(mine ? '/api/media/calendar-link' : '/api/calendar-link');
  // CAL-02: the calendar's releases in a phone's or computer's own calendar.
  let open = $state(false);
  let link = $state<string | null | undefined>(undefined); // null: there is none
  let error = $state('');
  let busy = $state(false);
  const full = (r: { path: string | null }) => (link = r.path && new URL(r.path, location.origin).href);
  async function run(action: () => Promise<unknown>, done = '') {
    busy = true;
    error = '';
    try {
      await action();
      if (done) toast(done);
    } catch (e) {
      error = message(e);
    } finally {
      busy = false;
    }
  }
  const load = () => run(async () => full(await get(path)));
  const make = (done: string) => run(async () => full(await post(path)), done);
  const remove = () => run(async () => { await api('DELETE', path); link = null; }, 'The link no longer works.');
</script>

<IconButton icon={icons.calendarLink} label={mine ? 'Show what is yours in your own calendar' : 'Show these releases in your own calendar'} onclick={() => { [open, link] = [true, undefined]; load(); }} />

<Modal bind:open title="Releases in your own calendar">
  {#if link === undefined}
    {#if error}<LoadError small text={error} retry={load} />{:else}<p class="muted small" role="status">Loading…</p>{/if}
  {:else if link === null}
    <p>A private link lets the calendar on your phone or computer show what comes out{mine ? ' of what you follow, asked for or have on My List' : ''}: Google Calendar, Apple Calendar and Outlook can all follow one. It updates by itself.</p>
    <p class="muted small">Anyone with the link can see the releases, and nothing else, without signing in.</p>
    <div class="actions"><button type="button" class="primary" disabled={busy} onclick={() => make('The link is ready.')}>Make a link</button></div>
  {:else}
    <label class="link">Link<input readonly value={link} onfocus={(e) => e.currentTarget.select()} /></label>
    <p class="small">In your calendar app, choose to add a calendar <strong>from a URL</strong> (Apple: “Add Subscription Calendar”) and paste it.</p>
    <p class="muted small">The device that reads it has to reach this address. Google Calendar and Outlook on the web read it from the internet, so an address that only works at home doesn't work there. Anyone with the link can see the releases.</p>
    <div class="actions">
      <button type="button" class="danger" disabled={busy} onclick={remove}>Turn off</button>
      <button type="button" disabled={busy} onclick={() => make('This is the new link. The old one no longer works.')}>Replace the link</button>
      <button type="button" class="primary" onclick={() => copyText(link!, 'Link copied.')}>Copy</button>
    </div>
  {/if}
  {#if error && link !== undefined}<p class="error small" role="alert">{error}</p>{/if}
</Modal>

<style>
  .link { display: flex; flex-direction: column; gap: 0.2rem; }
  .link input { width: 100%; }
  .actions { flex-wrap: wrap; }
</style>
