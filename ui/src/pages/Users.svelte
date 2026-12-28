<script lang="ts">
  import { loadSources, sources } from '../lib/titles.svelte';
  import LoadError from '../components/LoadError.svelte';
  import Modal from '../components/Modal.svelte';
  import Who from '../components/Who.svelte';
  import AgeField from '../components/AgeField.svelte';
  import Invitations from '../components/Invitations.svelte';
  import { toast, copyText } from '../lib/toast.svelte';
  import { date } from '../lib/library';
  import { ago } from '../lib/cache.svelte';
  import { poller } from '../lib/poll';
  import { clock } from '../lib/scrub.svelte';
  import { api, get, post, put, message, ApiError } from '../lib/api';
  import { session, refreshSession, type Role } from '../lib/session.svelte';

  // USERS-12..15: the accounts, and adding and changing the others.
  // USERS-36: up to what age's movies and shows an account sees
  interface Limits { daily_minutes: number | null; bed_start: string | null; bed_end: string | null }
  interface Account extends Limits { weekend: Limits | null;  watched_today: number; extra_today: number; asked_for_time: boolean; auto_movie_profile: number | null; auto_show_profile: number | null; requests_per_month: number | null; max_age: number | null; id: number; username: string; role: Role; two_factor_enabled: boolean; must_change_password: boolean; created_at: string; last_seen_at: string | null; playing: { title: string; position: number; duration: number; song: boolean }[] }
  type Act = 'add' | 'role' | 'age' | 'screen' | 'requests' | 'password' | 'twofa' | 'remove';

  const roles: Record<Role, string> = { admin: 'Admin', user: 'User' };
  const titles: Record<Act, string> = { add: 'Add user', role: 'Change role', age: 'Set age limit', screen: 'Set screen time', requests: 'Set request rules', password: 'Reset password', twofa: 'Turn off two-factor sign-in', remove: 'Remove account' };

  let accounts = $state<Account[] | null>(null);
  let loadError = $state('');
  let act = $state<Act | null>(null);
  let who = $state<Account | null>(null); // null while adding
  let username = $state('');
  let role = $state<Role>('user');
  let maxAge = $state<number | null>(null);
  let password = $state('');
  let shown = $state(false);
  let busy = $state(false);
  let error = $state('');
  let fields = $state<Record<string, string[]>>({});

  const otherRole = $derived<Role>(who?.role === 'admin' ? 'user' : 'admin');

  let invitations = $state<Invitations>();
  async function load() {
    void invitations?.load(); // USERS-39: one that was used is an account now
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

  // REQ-14: requests go to the first Radarr and Sonarr, so the quality profiles are theirs
  let rules = $state<{ movie: number | null; show: number | null; most: number | null }>({ movie: null, show: null, most: null });
  let profiles = $state<{ movie: Profile[]; show: Profile[] } | null>(null);
  interface Profile { id: number; name: string }
  async function loadProfiles() {
    try {
      if (!sources.list) await loadSources();
      const of = async (app: string) => {
        const all = (sources.list ?? []).filter((s) => s.app === app);
        const first = all.find((s) => s.primary) ?? all[0];
        return first ? get<Profile[]>(`/api/instances/${first.instance_id}/quality-profiles`) : [];
      };
      const [movie, show] = await Promise.all([of('radarr'), of('sonarr')]);
      profiles = { movie, show };
    } catch (e) {
      error = message(e);
    }
  }
  // USERS-38
  interface Time { limited: boolean; hours: number; minutes: number; bed: boolean; from: string; until: string }
  const timeOf = ({ daily_minutes: m, bed_start, bed_end }: Limits): Time => ({ limited: m !== null, hours: Math.floor((m ?? 120) / 60), minutes: (m ?? 120) % 60, bed: !!bed_start, from: bed_start?.slice(0, 5) ?? '20:00', until: bed_end?.slice(0, 5) ?? '07:00' });
  const limitsOf = (t: Time): Limits => ({ daily_minutes: t.limited ? (t.hours || 0) * 60 + (t.minutes || 0) : null, bed_start: t.bed ? `${t.from}:00` : null, bed_end: t.bed ? `${t.until}:00` : null });
  const none: Limits = { daily_minutes: null, bed_start: null, bed_end: null };
  let time = $state(timeOf(none));
  let weekend = $state(timeOf(none)); // USERS-42
  let ownWeekend = $state(false);
  const length = (m: number) => [m >= 60 && `${Math.floor(m / 60)} h`, (m % 60 || !m) && `${m % 60} min`].filter(Boolean).join(' ');
  const screenTime = (a: Limits) => [a.daily_minutes !== null && `${length(a.daily_minutes)} a day`, a.bed_start && a.bed_end && `not ${a.bed_start.slice(0, 5)}–${a.bed_end.slice(0, 5)}`].filter(Boolean).join(', ') || 'No limit';
  /** USERS-40 */
  async function giveTime(a: Account, minutes: number) {
    busy = true;
    try {
      await post(`/api/users/${a.id}/screen-time/more`, { minutes });
      toast(`${a.username} can watch ${minutes} more minutes today.`);
      act = null;
      await load();
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
  const auto = (a: Account) => [a.auto_movie_profile && 'movies', a.auto_show_profile && 'shows'].filter(Boolean).join(' and ');

  function open(what: Act, account: Account | null = null) {
    [act, who, username, role, maxAge, password, shown, error, fields] = [what, account, '', 'user', account?.max_age ?? null, random(), false, '', {}];
    if (what === 'screen') [time, weekend, ownWeekend] = [timeOf(account!), timeOf(account!.weekend ?? account!), !!account!.weekend];
    if (what === 'requests') { rules = { movie: account!.auto_movie_profile, show: account!.auto_show_profile, most: account!.requests_per_month }; void loadProfiles(); }
  }

  async function sendLink() {
    [busy, error] = [true, ''];
    try {
      await invitations!.passwordLink(who!.id, who!.username);
      act = null;
    } catch (e) {
      error = message(e);
    } finally {
      busy = false;
    }
  }
  async function submit(event: SubmitEvent) {
    event.preventDefault();
    const [name, path] = [who?.username ?? username.trim(), `/api/users/${who?.id}`];
    [busy, error, fields] = [true, '', {}];
    try {
      if (act === 'add') await post('/api/users', { username: name, role, password, max_age: role === 'user' ? maxAge : null });
      else if (act === 'age') await put(`${path}/max-age`, { max_age: maxAge });
      else if (act === 'screen') await put(`${path}/screen-time`, { ...limitsOf(time), weekend: ownWeekend ? limitsOf(weekend) : null });
      else if (act === 'requests') await put(`${path}/requests`, { auto_movie_profile: rules.movie, auto_show_profile: rules.show, requests_per_month: rules.most ?? null });
      else if (act === 'role') await put(`${path}/role`, { role: otherRole });
      else if (act === 'password') await put(`${path}/password`, { password });
      else if (act === 'twofa') await api('DELETE', `${path}/two-factor`);
      else await api('DELETE', path);
      toast({
        add: `${name} can sign in now, and chooses a new password first.`,
        role: `${name} is now ${otherRole === 'admin' ? 'an admin' : 'a user'}.`,
        age: maxAge === null ? `${name} sees every movie and show now.` : `${name} sees only movies and shows for age ${maxAge} and under now.`,
        screen: `Changed the screen time of ${name}.`,
        requests: `Changed what ${name} can ask for.`,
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
  {#if accounts}
    <div class="tools">
      <button onclick={() => open('add')}>Add user</button>
      <button class="primary" onclick={() => invitations?.invite()}>Invite</button>
    </div>
  {/if}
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
        <thead><tr><th>Name</th><th>Role</th><th>Age limit</th><th>Screen time</th><th>Requests</th><th>Two-factor</th><th>Password</th><th>Last here</th><th>Added</th><th></th></tr></thead>
        <tbody>
          {#each accounts as a (a.id)}
            {@const own = a.username === session.username}
            <tr>
              <td class="primary"><Who name={a.username} />{#if own}{' '}<span class="badge muted">You</span>{/if}</td>
              <td><span class="badge" class:good={a.role === 'admin'} class:muted={a.role === 'user'}>{roles[a.role]}</span></td>
              <td data-label="Age limit">{a.role === 'admin' || a.max_age === null ? 'None' : a.max_age === 0 ? 'All ages' : a.max_age}</td>
              <td data-label="Screen time">{#if a.role === 'user'}{screenTime(a)}{#if a.weekend}{' '}<span class="muted">Weekend: {screenTime(a.weekend)}.</span>{/if}{#if a.watched_today}{' '}<span class="muted">Today {length(a.watched_today)}</span>{/if}{#if a.extra_today}{' '}<span class="muted">and {length(a.extra_today)} more given</span>{/if}
                {#if a.asked_for_time}<span class="asks"><strong>Asks for more</strong> {@render more(a)}</span>{/if}{:else}None{/if}</td>
              <td data-label="Requests">{a.role === 'admin' ? '' : [auto(a) ? `Adds ${auto(a)} at once` : 'An admin answers', a.requests_per_month !== null && `${a.requests_per_month} a month`].filter(Boolean).join(', ')}</td>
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
                  {#if a.role === 'user'}<button type="button" class="link" onclick={() => open('age', a)} aria-label={`Set the age limit of ${a.username}`}>Age limit</button>
                    <button type="button" class="link" onclick={() => open('screen', a)} aria-label={`Set the screen time of ${a.username}`}>Screen time</button>
                    {#if a.max_age !== null || a.daily_minutes !== null || a.bed_start || a.weekend}<a href={`/users/${a.id}/history`} aria-label={`What ${a.username} watched`}>History</a>{/if}
                    <button type="button" class="link" onclick={() => open('requests', a)} aria-label={`Set the request rules of ${a.username}`}>Requests</button>{/if}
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
<Invitations bind:this={invitations} />

{#snippet more(a: Account)}
  {#each [15, 30, 60] as m (m)}<button type="button" disabled={busy} onclick={() => giveTime(a, m)} title={`${m} more minutes today`} aria-label={`Give ${a.username} ${m} more minutes today`}>+{m}</button>{/each}
{/snippet}

{#snippet limits(t: Time, of: string)}
  <label class="check"><input type="checkbox" bind:checked={t.limited} /> At most a certain time each day</label>
  {#if t.limited}
    <div class="time">
      <label>Hours <input type="number" min="0" max="24" step="1" required bind:value={t.hours} /></label>
      <label>Minutes <input type="number" min="0" max="59" step="1" required bind:value={t.minutes} /></label>
    </div>
  {/if}
  {#if fields[`${of}daily_minutes`]}<p class="error small" role="alert">{fields[`${of}daily_minutes`][0]}</p>{/if}
  <label class="check"><input type="checkbox" bind:checked={t.bed} /> Not at night</label>
  {#if t.bed}
    <div class="time">
      <label>From <input type="time" required bind:value={t.from} /></label>
      <label>Until <input type="time" required bind:value={t.until} /></label>
    </div>
  {/if}
  {#if fields[`${of}bed_end`]}<p class="error small" role="alert">{fields[`${of}bed_end`][0]}</p>{/if}
{/snippet}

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
      {#if role === 'user'}<AgeField bind:value={maxAge} problem={fields.max_age?.[0]} />{/if}
      {@render firstPassword()}
    {:else if act === 'age'}
      <p>What <strong>{who?.username}</strong> may see:</p>
      <AgeField bind:value={maxAge} problem={fields.max_age?.[0]} />
    {:else if act === 'screen'}
      {#if who && (who.daily_minutes !== null || who.bed_start || who.weekend)}<p class="asks">More minutes, for today only: {@render more(who)}</p>{/if}
      <p>How long <strong>{who?.username}</strong> may watch movies and shows. Music doesn't count, and nothing else changes.</p>
      {@render limits(time, '')}
      <label class="check"><input type="checkbox" bind:checked={ownWeekend} onchange={() => { if (ownWeekend && !who?.weekend) weekend = { ...time }; }} /> Different at the weekend</label>
      {#if ownWeekend}
        <fieldset><legend>Weekend</legend>
          <p class="small muted">The time is for Saturday and Sunday; the bedtime is for Friday and Saturday night.</p>
          {@render limits(weekend, 'weekend.')}
        </fieldset>
      {/if}
      <p class="small muted">By the server's clock. A video that plays stops when the time is over, and keeps its place. An account with a screen time can't download videos: those would play without it.</p>
    {:else if act === 'requests'}
      <p>What happens when <strong>{who?.username}</strong> asks for something that isn't here:</p>
      {#if !profiles && !error}<p role="status"><span class="spinner"></span> Loading…</p>{/if}
      {#each [['movie', 'Movies'], ['show', 'Shows']] as const as [kind, label] (kind)}
        {#if profiles?.[kind].length}
          <label>{label}
            <select bind:value={rules[kind]}>
              <option value={null}>An admin answers</option>
              {#each profiles[kind] as p (p.id)}<option value={p.id}>Add at once, as {p.name}</option>{/each}
              {#if rules[kind] !== null && !profiles[kind].some((p) => p.id === rules[kind])}<option value={rules[kind]}>Add at once, with a quality profile that is gone</option>{/if}
            </select>
          </label>
        {/if}
      {/each}
      <label>At most this many a month <input type="number" min="0" max="1000" step="1" bind:value={rules.most} placeholder="No limit" /></label>
      {#if fields.requests_per_month}<p class="error small" role="alert">{fields.requests_per_month[0]}</p>{/if}
      <p class="small muted">Requests you decline don't count. When something can't be added at once, it waits for an admin like any other.</p>
    {:else if act === 'role'}
      <p>Make <strong>{who?.username}</strong> {otherRole === 'admin' ? 'an admin? Admins can do everything, including changing settings, deleting media and managing accounts.' : 'a user? They can then only play and download media.'}</p>
      <p class="small muted">They have to sign in again.</p>
    {:else if act === 'password'}
      <p>Give <strong>{who?.username}</strong> a new first password? They are signed out everywhere.</p>
      {@render firstPassword()}
      <p class="small muted">Did they forget it? <button type="button" class="link" disabled={busy} onclick={sendLink}>Make a link instead</button> with which they choose a new one themselves.</p><!-- AUTH-13 -->
    {:else if act === 'twofa'}
      <p>Let <strong>{who?.username}</strong> sign in with only a password? Do this when they lost their phone. They can set it up again on their Account page.</p>
    {:else if act === 'remove'}
      <p>Remove <strong>{who?.username}</strong>? Everything kept for this account is deleted: likes, playlists, ratings, My List, other lists (also shared ones) and watch progress. This can't be undone.</p>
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
  .asks { display: flex; flex-wrap: wrap; align-items: center; gap: 0.4rem; }
  .asks button { padding-inline: 0.5rem; }
  .asks strong { flex-basis: 100%; }
  .playing { display: block; min-width: 11rem; }
  fieldset { display: grid; gap: 0.75rem; margin: 0; padding: 0.75rem 1rem; border: 1px solid var(--border); border-radius: var(--radius-sm); }
  fieldset p { margin: 0; }
  .time { display: flex; flex-wrap: wrap; gap: 0.75rem 1rem; }
  .time input { width: 8rem; }
  .row-acts { min-width: 11.5rem; }
  .row-acts > * { margin-right: 0.75rem; white-space: nowrap; }
  td .badge { margin-left: 0.25rem; }
  td > .badge:first-child { margin-left: 0; }
  .pw-acts { display: flex; flex-wrap: wrap; gap: 0.25rem 1rem; }
  @media (max-width: 600px) { .row-acts { min-width: 0; flex-basis: 100%; display: flex; flex-wrap: wrap; gap: 0.25rem 1rem; } .row-acts > * { margin-right: 0; } }
</style>
