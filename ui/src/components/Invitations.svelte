<script lang="ts">
  import { api, get, post, message, ApiError } from '../lib/api';
  import { inviteLink } from '../lib/invite';
  import { date } from '../lib/library';
  import { copyText, toast } from '../lib/toast.svelte';
  import AgeField from './AgeField.svelte';
  import Modal from './Modal.svelte';

  // USERS-39: links with which people make their own account, once each
  interface Invitation { id: number; name: string; max_age: number | null; by: string; created_at: string; expires_at: string }

  let list = $state<Invitation[]>([]);
  let dialog = $state<'new' | 'withdraw' | null>(null);
  let who = $state<Invitation | null>(null); // being withdrawn
  let name = $state('');
  let maxAge = $state<number | null>(null);
  let days = $state(7);
  let made = $state<{ link: string; known: boolean; until: string; whose?: string } | null>(null);
  let busy = $state(false);
  let error = $state('');
  let fields = $state<Record<string, string[]>>({});
  const canShare = typeof navigator.share === 'function'; // only over https

  export async function load() {
    try {
      list = await get<Invitation[]>('/api/users/invitations');
    } catch (e) {
      toast(message(e), false);
    }
  }
  void load();
  export function invite() {
    [dialog, name, maxAge, days, made, error, fields] = ['new', '', null, 7, null, '', {}];
  }

  /** AUTH-13: a link with which this account chooses a new password. */
  export async function passwordLink(id: number, username: string) {
    const m = await post<{ token: string; public_url: string | null; expires_at: string }>(`/api/users/${id}/password-link`);
    made = { link: inviteLink(m.public_url ?? location.origin, m.token, 'password'), known: m.public_url !== null, until: m.expires_at, whose: username };
    dialog = 'new';
  }

  async function run(event: SubmitEvent, action: () => Promise<void>) {
    event.preventDefault();
    [busy, error, fields] = [true, '', {}];
    try {
      await action();
    } catch (e) {
      if (e instanceof ApiError) fields = e.fields;
      if (!Object.keys(fields).length) error = message(e);
    } finally {
      busy = false;
    }
    await load();
  }
  const create = (event: SubmitEvent) => run(event, async () => {
    const m = await post<{ token: string; public_url: string | null; expires_at: string }>('/api/users/invitations', { name: name.trim(), max_age: maxAge, days });
    made = { link: inviteLink(m.public_url ?? location.origin, m.token), known: m.public_url !== null, until: m.expires_at };
  });
  const withdraw = (event: SubmitEvent) => run(event, async () => {
    await api('DELETE', `/api/users/invitations/${who!.id}`);
    toast('Withdrew the invitation. Its link no longer works.');
    dialog = null;
  });
  async function share() {
    try {
      await navigator.share({ title: made!.whose ? 'A new password for RnHuntarr' : 'Invitation to RnHuntarr', url: made!.link });
    } catch (e) {
      if (!(e instanceof DOMException && e.name === 'AbortError')) toast("Couldn't share the link.", false); // else closed without choosing
    }
  }
</script>

{#if list.length}
  <section class="card">
    <h2>Open invitations</h2>
    <div class="table-wrap">
      <table class="small stack">
        <thead><tr><th>For</th><th>Age limit</th><th>Made by</th><th>Works until</th><th></th></tr></thead>
        <tbody>
          {#each list as i (i.id)}
            <tr>
              <td class="primary">{i.name || 'Anyone with the link'}</td>
              <td data-label="Age limit">{i.max_age === null ? 'None' : i.max_age === 0 ? 'All ages' : i.max_age}</td>
              <td data-label="Made by">{i.by}</td>
              <td data-label="Works until">{date(i.expires_at)}</td>
              <td><button type="button" class="link danger" onclick={() => ([dialog, who, error, fields] = ['withdraw', i, '', {}])} aria-label={`Withdraw the invitation ${i.name ? `for ${i.name}` : 'for anyone with the link'}`}>Withdraw</button></td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  </section>
{/if}

<Modal bind:open={() => dialog !== null, (v) => { if (!v) dialog = null; }} title={dialog === 'withdraw' ? 'Withdraw invitation' : made?.whose ? 'Password link ready' : made ? 'Invitation ready' : 'Invite someone'}>
  {#if dialog === 'withdraw'}
    <form onsubmit={withdraw}>
      <p>Withdraw the invitation for <strong>{who?.name || 'anyone with the link'}</strong>? Its link stops working.</p>
      {#if error}<p class="error small" role="alert">{error}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (dialog = null)}>Cancel</button>
        <button class="danger" disabled={busy}>Withdraw</button>
      </div>
    </form>
  {:else if made}
    <div class="made">
      {#if made.whose}<p>Send this link to <strong>{made.whose}</strong>, and to nobody else: whoever opens it chooses the password. It works once, for a day. Their old password works until then.</p>
      {:else}<p>Send this link to one person. It works once, until {date(made.until)}, and lets whoever opens it first make an account.</p>{/if}
      <label>Link <input readonly value={made.link} onfocus={(e) => e.currentTarget.select()} /></label>
      <p class="small muted">Copy it now: it can't be shown again.
        {#if !made.known}It uses the address you are on now. If others need another one, set <a href="/settings#notifications">Public URL</a> first and make a new link.{/if}</p>
      <div class="actions">
        <button type="button" onclick={() => (dialog = null)}>Done</button>
        {#if canShare}<button type="button" onclick={share}>Share</button>{/if}
        <button type="button" class="primary" onclick={() => copyText(made!.link, 'Link copied.')}>Copy link</button>
      </div>
    </div>
  {:else}
    <form onsubmit={create}>
      <p class="small muted">You get a link to send. The person who opens it chooses their own password, and can then play and download media, like any user.</p>
      <label>Name (optional) <input bind:value={name} autocomplete="off" minlength="3" maxlength="64" /></label>
      {#if fields.name}<p class="error small" role="alert">{fields.name[0]}</p>{/if}
      <AgeField bind:value={maxAge} problem={fields.max_age?.[0]} />
      <label>The link works for
        <select bind:value={days}>
          <option value={1}>1 day</option><option value={7}>7 days</option><option value={30}>30 days</option>
        </select>
      </label>
      {#if fields.days}<p class="error small" role="alert">{fields.days[0]}</p>{/if}
      {#if error}<p class="error small" role="alert">{error}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (dialog = null)}>Cancel</button>
        <button class="primary" disabled={busy}>Make link</button>
      </div>
    </form>
  {/if}
</Modal>

<style>
  .card { max-width: 70rem; margin-top: 1rem; }
  .made { display: grid; gap: 0.75rem; }
  .made label { display: grid; gap: 0.35rem; }
  .made p { margin: 0; }
  .made .actions { justify-content: flex-end; }
</style>
