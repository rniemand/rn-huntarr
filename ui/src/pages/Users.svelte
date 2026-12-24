<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import Modal from '../components/Modal.svelte';
  import { toast, copyText } from '../lib/toast.svelte';
  import { date } from '../lib/library';
  import { ago } from '../lib/cache.svelte';
  import { poller } from '../lib/poll';
  import { clock } from '../lib/scrub.svelte';
  import { api, get, post, put, message, ApiError } from '../lib/api';
  import { session, refreshSession, type Role } from '../lib/session.svelte';

  // USERS-12..15: the accounts, and adding and changing the others.
  interface Account { id: number; username: string; role: Role; two_factor_enabled: boolean; must_change_password: boolean; created_at: string; last_seen_at: string | null; playing: { title: string; position: number; duration: number; song: boolean }[] }
  type Act = 'add' | 'role' | 'password' | 'twofa' | 'remove';

  const roles: Record<Role, string> = { admin: 'Admin', user: 'User' };
  const titles: Record<Act, string> = { add: 'Add user', role: 'Change role', password: 'Reset password', twofa: 'Turn off two-factor sign-in', remove: 'Remove account' };

  let accounts = $state<Account[] | null>(null);
  let loadError = $state('');
  let act = $state<Act | null>(null);
  let who = $state<Account | null>(null); // null while adding
  let username = $state('');
  let role = $state<Role>('user');
  let password = $state('');
  let shown = $state(false);
  let busy = $state(false);
  let error = $state('');
  let fields = $state<Record<string, string[]>>({});

  const otherRole = $derived<Role>(who?.role === 'admin' ? 'user' : 'admin');

  async function load() {
    try {
      accounts = await get<Account[]>('/api/users');
      loadError = '';
    } catch (e) {
      if (accounts) toast(message(e), false); // the list already shown stays
      else loadError = message(e);
    }
  }
  // USERS-34/35: who is here, and what they play
  const poll = poller(load, 30_000);
  poll.run();
  $effect(() => poll.start());
  const here = (a: Account) => {
    if (!a.last_seen_at) return 'Not yet';
    const seconds = (Date.now() - Date.parse(a.last_seen_at)) / 1000;
    return seconds < 150 ? 'Now' : `${ago(seconds)} ago`;
  };

  /** 16 characters without look-alikes: 80 random bits. */
  const random = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) => 'abcdefghijkmnpqrstuvwxyz23456789'[b % 32]).join('');

  function open(what: Act, account: Account | null = null) {
    [act, who, username, role, password, shown, error, fields] = [what, account, '', 'user', random(), false, '', {}];
  }

  async function submit(event: SubmitEvent) {
    event.preventDefault();
    const [name, path] = [who?.username ?? username.trim(), `/api/users/${who?.id}`];
    [busy, error, fields] = [true, '', {}];
    try {
      if (act === 'add') await post('/api/users', { username: name, role, password });
      else if (act === 'role') await put(`${path}/role`, { role: otherRole });
      else if (act === 'password') await put(`${path}/password`, { password });
      else if (act === 'twofa') await api('DELETE', `${path}/two-factor`);
      else await api('DELETE', path);
      toast({
        add: `${name} can sign in now, and chooses a new password first.`,
        role: `${name} is now ${otherRole === 'admin' ? 'an admin' : 'a user'}.`,
        password: `${name} has to sign in with the new password, and then change it.`,
        twofa: `${name} signs in without a code now.`,
        remove: `${name} was removed.`,
      }[act!]);
      act = null;
      refreshSession().catch(() => {}); // USERS-06: whether there are other accounts
      await load();
    } catch (e) {
      if (e instanceof ApiError) fields = e.fields;
      if (!Object.keys(fields).length) error = message(e);
    } finally {
      busy = false;
    }
  }
</script>

<div class="page-head">
  <h1>Users</h1>
  {#if accounts}<button class="primary" onclick={() => open('add')}>Add user</button>{/if}
</div>

{#if loadError}
  <LoadError text={loadError} />
{:else if !accounts}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <section class="card">
    <p class="small muted">Users can play and download your music, shows and movies. Admins can do everything, like you.</p>
    <div class="table-wrap">
      <table class="small stack">
        <thead><tr><th>Name</th><th>Role</th><th>Two-factor</th><th>Password</th><th>Last here</th><th>Added</th><th></th></tr></thead>
        <tbody>
          {#each accounts as a (a.id)}
            {@const own = a.username === session.username}
            <tr>
              <td class="primary">{a.username}{#if own}{' '}<span class="badge muted">You</span>{/if}</td>
              <td><span class="badge" class:good={a.role === 'admin'} class:muted={a.role === 'user'}>{roles[a.role]}</span></td>
              <td data-label="Two-factor">{a.two_factor_enabled ? 'On' : 'Off'}</td>
              <td data-label="Password">{a.must_change_password ? 'Not changed yet' : 'Own'}</td>
              <td data-label="Last here">{here(a)}
                {#each a.playing as p (`${p.song}${p.title}`)}<span class="playing">{p.song ? 'Listened to' : 'Watching'} {p.title}{#if p.duration > 0}{' '}<span class="muted">{clock(p.position)} of {clock(p.duration)}</span>{/if}</span>{/each}
              </td>
              <td data-label="Added">{date(a.created_at)}</td>
              <td class="row-acts">
                {#if own}
                  <a href="/user">Your account</a>
                {:else if a.id === 1}
                  <span class="muted">First account</span>
                {:else}
                  <button type="button" class="link" onclick={() => open('role', a)} aria-label={`Change the role of ${a.username}`}>Change role</button>
                  <button type="button" class="link" onclick={() => open('password', a)} aria-label={`Reset the password of ${a.username}`}>Reset password</button>
                  {#if a.two_factor_enabled}
                    <button type="button" class="link" onclick={() => open('twofa', a)} aria-label={`Turn off two-factor for ${a.username}`}>Turn off two-factor</button>
                  {/if}
                  <button type="button" class="link danger" onclick={() => open('remove', a)} aria-label={`Remove ${a.username}`}>Remove</button>
                {/if}
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  </section>
{/if}

{#snippet firstPassword()}
  <label>First password <input type={shown ? 'text' : 'password'} bind:value={password} autocomplete="new-password" minlength="8" required /></label>
  <div class="pw-acts small">
    <button type="button" class="link" onclick={() => (shown = !shown)}>{shown ? 'Hide' : 'Show'}</button>
    <button type="button" class="link" onclick={() => copyText(password, 'Password copied.')}>Copy</button>
    <button type="button" class="link" onclick={() => (password = random())}>New random password</button>
  </div>
  {#if fields.password}<p class="error small" role="alert">{fields.password[0]}</p>{/if}
  <p class="small muted">Copy it now: it can't be shown again. It has to be changed at the first sign-in.</p>
{/snippet}

<Modal bind:open={() => act !== null, (v) => { if (!v) act = null; }} title={act ? titles[act] : ''}>
  <form onsubmit={submit}>
    {#if act === 'add'}
      <label>Name <input bind:value={username} autocomplete="off" minlength="3" maxlength="64" required /></label>
      {#if fields.username}<p class="error small" role="alert">{fields.username[0]}</p>{/if}
      <label>Role
        <select bind:value={role}>
          <option value="user">User: plays and downloads media</option>
          <option value="admin">Admin: everything, like you</option>
        </select>
      </label>
      {@render firstPassword()}
    {:else if act === 'role'}
      <p>Make <strong>{who?.username}</strong> {otherRole === 'admin' ? 'an admin? Admins can do everything, including changing settings, deleting media and managing accounts.' : 'a user? They can then only play and download media.'}</p>
      <p class="small muted">They have to sign in again.</p>
    {:else if act === 'password'}
      <p>Give <strong>{who?.username}</strong> a new first password? They are signed out everywhere.</p>
      {@render firstPassword()}
    {:else if act === 'twofa'}
      <p>Let <strong>{who?.username}</strong> sign in with only a password? Do this when they lost their phone. They can set it up again on their Account page.</p>
    {:else if act === 'remove'}
      <p>Remove <strong>{who?.username}</strong>? Everything kept for this account is deleted: likes, playlists, ratings, My List and watch progress. This can't be undone.</p>
    {/if}
    {#if error}<p class="error small" role="alert">{error}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (act = null)}>Cancel</button>
      <button class={act === 'remove' || act === 'twofa' ? 'danger' : 'primary'} disabled={busy}>{act === 'remove' ? 'Remove' : act === 'twofa' ? 'Turn off' : act ? titles[act] : ''}</button>
    </div>
  </form>
</Modal>

<style>
  .card { max-width: 70rem; }
  .playing { display: block; min-width: 11rem; }
  .row-acts { white-space: nowrap; }
  .row-acts > * + * { margin-left: 0.75rem; }
  td .badge { margin-left: 0.25rem; }
  td > .badge:first-child { margin-left: 0; }
  .pw-acts { display: flex; flex-wrap: wrap; gap: 0.25rem 1rem; }
  @media (max-width: 600px) { .row-acts { white-space: normal; flex-basis: 100%; display: flex; flex-wrap: wrap; gap: 0.25rem 1rem; } .row-acts > * + * { margin-left: 0; } }
</style>
