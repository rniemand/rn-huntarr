<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { get, post, put, message, ApiError } from '../lib/api';
  import { refreshSession } from '../lib/session.svelte';
  import TwoFactorSetup from '../components/TwoFactorSetup.svelte';
  import Tabs from '../components/Tabs.svelte';
  import Modal from '../components/Modal.svelte';

  // AUTH-04: change username, change password, 2FA on/off. UI-12: Account / Two-factor tabs; each change in a static modal.
  interface User { username: string; two_factor_enabled: boolean }

  let user = $state<User | null>(null);
  let loadError = $state('');

  let newName = $state('');
  let namePassword = $state('');
  let currentPassword = $state('');
  let newPassword = $state('');
  let confirmPassword = $state('');
  let offPassword = $state('');
  let offCode = $state('');
  let notes = $state<Record<string, { ok: boolean; text: string; fields?: Record<string, string[]> }>>({});
  let busy = $state(false);
  let note = $state<{ ok: boolean; text: string } | null>(null); // the last change, shown on the tab

  const tabs = [['account', 'Account'], ['twofa', 'Two-factor']] as const;
  let tab = $state<'account' | 'twofa'>('account');
  let modal = $state<'' | 'name' | 'password' | 'twofa-on' | 'twofa-off'>('');
  const titles = { name: 'Change username', password: 'Change password', 'twofa-on': 'Set up two-factor sign-in', 'twofa-off': 'Turn off two-factor sign-in' };

  function openModal(which: typeof modal) {
    notes = {};
    note = null;
    if (user) newName = user.username;
    namePassword = currentPassword = newPassword = confirmPassword = offPassword = offCode = '';
    modal = which;
  }
  // A successful change closes its modal and reports on the tab.
  function done(text: string) {
    modal = '';
    note = { ok: true, text };
  }

  async function load() {
    try {
      user = await get<User>('/api/user');
      newName = user.username;
    } catch (e) {
      loadError = message(e);
    }
  }
  load();

  async function act(key: string, action: () => Promise<string>) {
    busy = true;
    delete notes[key];
    try {
      done(await action());
    } catch (e) {
      notes[key] = { ok: false, text: message(e), fields: e instanceof ApiError ? e.fields : {} };
    } finally {
      busy = false;
    }
  }

  const fieldError = (key: string, field: string) => notes[key]?.fields?.[field]?.[0];

  function changeName(event: SubmitEvent) {
    event.preventDefault();
    act('name', async () => {
      user = await put<User>('/api/user/username', { username: newName.trim(), password: namePassword });
      namePassword = '';
      await refreshSession(); // the sidebar shows the name
      return 'Username changed.';
    });
  }

  function changePassword(event: SubmitEvent) {
    event.preventDefault();
    if (newPassword !== confirmPassword) {
      notes.password = { ok: false, text: 'The new passwords do not match.' };
      return;
    }
    act('password', async () => {
      await put('/api/user/password', { current_password: currentPassword, new_password: newPassword });
      currentPassword = newPassword = confirmPassword = '';
      return 'Password changed. Other signed-in browsers have been signed out.';
    });
  }

  function disable(event: SubmitEvent) {
    event.preventDefault();
    act('twofa', async () => {
      user = await post<User>('/api/user/2fa/disable', { password: offPassword, code: offCode });
      offPassword = offCode = '';
      return 'Two-factor sign-in is off.';
    });
  }

  async function enabled() {
    await load();
    done('Two-factor sign-in is on. You will need a code each time you sign in.');
  }
</script>

<h1>User</h1>

{#if loadError}
  <LoadError text={loadError} />
{:else if !user}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <Tabs {tabs} bind:active={tab} label="User" />
  <div class="user-page" role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`}>
    {#if note}<p class="small" class:ok={note.ok} role="status">{note.text}</p>{/if}
    {#if tab === 'account'}
      <section class="card rows">
        <div class="row">
          <div><span class="label">Username</span><strong>{user.username}</strong></div>
          <button onclick={() => openModal('name')}>Change</button>
        </div>
        <div class="row">
          <div><span class="label">Password</span><span class="muted">••••••••</span></div>
          <button onclick={() => openModal('password')}>Change</button>
        </div>
      </section>
    {:else}
      <section class="card rows">
        <div class="row">
          <div>
            <span class="label">Two-factor sign-in</span>
            {#if user.two_factor_enabled}
              <span><span class="badge good">On</span> A code from your authenticator app is needed at every sign-in.</span>
            {:else}
              <span><span class="badge muted">Off</span> Add a code from an authenticator app to every sign-in.</span>
            {/if}
          </div>
          {#if user.two_factor_enabled}
            <button class="danger" onclick={() => openModal('twofa-off')}>Turn off</button>
          {:else}
            <button class="primary" onclick={() => openModal('twofa-on')}>Set up</button>
          {/if}
        </div>
      </section>
    {/if}
  </div>
{/if}

<Modal bind:open={() => modal !== '', (v) => { if (!v) modal = ''; }} title={modal ? titles[modal] : ''}>
  {#if modal === 'name'}
    <form onsubmit={changeName}>
      <label>New username <input bind:value={newName} autocomplete="username" minlength="3" maxlength="64" required /></label>
      {#if fieldError('name', 'username')}<p class="error small">{fieldError('name', 'username')}</p>{/if}
      <label>Password <input type="password" bind:value={namePassword} autocomplete="current-password" required /></label>
      {#if fieldError('name', 'password')}<p class="error small">{fieldError('name', 'password')}</p>{/if}
      {#if notes.name && !notes.name.fields?.username && !notes.name.fields?.password}<p class="error small" role="alert">{notes.name.text}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (modal = '')}>Cancel</button>
        <button class="primary" disabled={busy || newName.trim() === user?.username || newName.trim().length < 3}>Change username</button>
      </div>
    </form>
  {:else if modal === 'password'}
    <form onsubmit={changePassword}>
      <label>Current password <input type="password" bind:value={currentPassword} autocomplete="current-password" required /></label>
      {#if fieldError('password', 'current_password')}<p class="error small">{fieldError('password', 'current_password')}</p>{/if}
      <label>New password <input type="password" bind:value={newPassword} autocomplete="new-password" minlength="8" required /></label>
      {#if fieldError('password', 'new_password')}<p class="error small">{fieldError('password', 'new_password')}</p>{/if}
      <label>Confirm new password <input type="password" bind:value={confirmPassword} autocomplete="new-password" required /></label>
      {#if notes.password && !notes.password.fields?.current_password && !notes.password.fields?.new_password}<p class="error small" role="alert">{notes.password.text}</p>{/if}
      <p class="small muted">Other signed-in browsers are signed out when the password changes.</p>
      <div class="actions">
        <button type="button" onclick={() => (modal = '')}>Cancel</button>
        <button class="primary" disabled={busy || newPassword.length < 8}>Change password</button>
      </div>
    </form>
  {:else if modal === 'twofa-on'}
    <TwoFactorSetup autostart ondone={enabled} oncancel={() => (modal = '')} />
  {:else if modal === 'twofa-off'}
    <form onsubmit={disable}>
      <p class="small muted">Enter your password and a current code from your authenticator app.</p>
      <label>Password <input type="password" bind:value={offPassword} autocomplete="current-password" required /></label>
      {#if fieldError('twofa', 'password')}<p class="error small">{fieldError('twofa', 'password')}</p>{/if}
      <label>Code <input bind:value={offCode} inputmode="numeric" autocomplete="one-time-code" maxlength="7" required /></label>
      {#if fieldError('twofa', 'code')}<p class="error small">{fieldError('twofa', 'code')}</p>{/if}
      {#if notes.twofa && !notes.twofa.fields?.password && !notes.twofa.fields?.code}<p class="error small" role="alert">{notes.twofa.text}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (modal = '')}>Cancel</button>
        <button class="danger" disabled={busy}>Turn off</button>
      </div>
    </form>
  {/if}
</Modal>

<style>
  .user-page { display: grid; gap: 1rem; max-width: 40rem; }
  .user-page > p { margin: 0; }
  .rows { padding: 0 1.25rem; }
  .row { display: flex; align-items: center; justify-content: space-between; gap: 1rem; padding: 1rem 0; }
  .row + .row { border-top: 1px solid var(--border); }
  .row > div { display: flex; flex-direction: column; gap: 0.2rem; }
  .label { color: var(--muted); font-size: 0.85rem; font-weight: 500; }
</style>
