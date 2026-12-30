<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import PasswordField from '../components/PasswordField.svelte';
  import { toast } from '../lib/toast.svelte';
  import { api, get, post, put, message, ApiError } from '../lib/api';
  import { refreshSession, session } from '../lib/session.svelte';
  import { ago } from '../lib/cache.svelte';
  import { date } from '../lib/library';
  import { navigate } from '../lib/router.svelte';
  import { addPasskey, whyNot } from '../lib/passkeys';
  import RecoveryCodes from '../components/RecoveryCodes.svelte';
  import TwoFactorSetup from '../components/TwoFactorSetup.svelte';
  import Tabs from '../components/Tabs.svelte';
  import Modal from '../components/Modal.svelte';
  import NewsList from '../components/NewsList.svelte';
  import { newsFor } from '../lib/whatsNew';
  import { accounts, loadAccounts } from '../lib/accounts.svelte';
  import { colours, pictures } from '../lib/looks';
  import AccountData from '../components/media/AccountData.svelte';
  import ListenBrainz from '../components/ListenBrainz.svelte';
  import ShowThumbs from '../components/media/ShowThumbs.svelte';
  import { savedTextSize, setTextSize, textSizes } from '../lib/textSize';
  import Who from '../components/Who.svelte';
  import RemoteToggle from '../components/RemoteToggle.svelte';
  import InstallApp from '../components/InstallApp.svelte';
  import { canTraceless, setTraceless, traceless } from '../lib/traceless.svelte';
  import PushToggle from '../components/media/PushToggle.svelte';

  // AUTH-04: change username, change password, 2FA on/off. UI-12: Account / Two-factor tabs; each change in a static modal.
  interface User { username: string; two_factor_enabled: boolean; recovery_codes_left: number }

  let user = $state<User | null>(null);
  let loadError = $state('');

  let pinSet = $state(false); // AUTH-15
  let pin = $state('');
  let pinPassword = $state('');
  let newName = $state('');
  let namePassword = $state('');
  let currentPassword = $state('');
  let newPassword = $state('');
  let confirmPassword = $state('');
  let offPassword = $state('');
  let offCode = $state('');
  let newCodes = $state<string[]>([]); // AUTH-16
  let notes = $state<Record<string, { ok: boolean; text: string; fields?: Record<string, string[]> }>>({});
  let busy = $state(false);

  const tabs = [['account', 'Account'], ['twofa', 'Two-factor'], ['passkeys', 'Passkeys'], ['devices', 'Devices'], ['news', 'What’s new']] as const;
  let tab = $state<(typeof tabs)[number][0]>('account');
  let modal = $state<'' | 'name' | 'password' | 'twofa-on' | 'twofa-off' | 'twofa-codes' | 'passkey' | 'passkey-off' | 'device' | 'devices' | 'look' | 'pin'>('');
  const titles = { pin: 'PIN', look: 'Your colour and picture', name: 'Change username', password: 'Change password', 'twofa-on': 'Set up two-factor sign-in', 'twofa-off': 'Turn off two-factor sign-in', 'twofa-codes': 'New recovery codes', passkey: 'Add a passkey', 'passkey-off': 'Remove passkey', device: 'Sign out a device', devices: 'Sign out the others' };

  function openModal(which: typeof modal) {
    notes = {};
    if (user) newName = user.username;
    namePassword = currentPassword = newPassword = confirmPassword = offPassword = offCode = passkeyName = passkeyPassword = pin = pinPassword = '';
    newCodes = [];
    modal = which;
  }
  // USERS-44
  const mine = $derived(accounts.list?.find((a) => a.username === user?.username));
  let chosen = $state({ colour: '', icon: '' });
  function pickLook() {
    chosen = { colour: mine?.colour ?? '', icon: mine?.icon ?? '' };
    openModal('look');
  }
  function saveLook(event: SubmitEvent) {
    event.preventDefault();
    act('look', async () => {
      await put('/api/user/look', chosen);
      await loadAccounts();
      return 'Saved. Others see it beside your name.';
    });
  }
  let textSize = $state<string>(savedTextSize()); // UI-84
  // A successful change closes its modal and says so.
  function done(text: string) {
    modal = '';
    toast(text);
  }

  async function load() {
    try {
      user = await get<User>('/api/user');
      newName = user.username;
      pinSet = (await get<{ set: boolean }>('/api/user/pin')).set;
    } catch (e) {
      loadError = message(e);
    }
  }
  load();

  // AUTH-08/09
  interface Device { id: string; device: string; address: string | null; created_at: string; last_seen_at: string; current: boolean }
  interface Passkey { id: number; name: string; host: string; created_at: string; last_used_at: string | null }
  let devices = $state<Device[] | null>(null);
  let passkeys = $state<Passkey[] | null>(null);
  let device = $state<Device | null>(null); // the one the dialog is about
  let passkey = $state<Passkey | null>(null);
  let passkeyName = $state('');
  let passkeyPassword = $state('');
  const cant = whyNot();
  const loadDevices = async () => void (devices = await get<Device[]>('/api/user/sessions'));
  const loadPasskeys = async () => void (passkeys = await get<Passkey[]>('/api/user/passkeys'));
  $effect(() => {
    if (tab === 'devices') loadDevices().catch((e) => toast(message(e), false));
    else if (tab === 'passkeys') loadPasskeys().catch((e) => toast(message(e), false));
  });
  const seen = (at: string) => { const s = (Date.now() - Date.parse(at)) / 1000; return s < 150 ? 'now' : `${ago(s)} ago`; };

  function submitPasskey(event: SubmitEvent) {
    event.preventDefault();
    act('passkey', async () => {
      if (!(await addPasskey(user!.username, passkeyPassword, passkeyName))) throw new Error("The browser didn't make one. Try again when you like.");
      await loadPasskeys();
      return 'Passkey added. Choose “Sign in with a passkey” the next time.';
    });
  }
  function confirm(event: SubmitEvent) {
    event.preventDefault();
    const [what, one, key] = [modal, device, passkey];
    act('confirm', async () => {
      if (what === 'passkey-off') {
        await api('DELETE', `/api/user/passkeys/${key!.id}`);
        await loadPasskeys();
        return `${key!.name} can't sign in any more.`;
      }
      await api('DELETE', what === 'devices' ? '/api/user/sessions' : `/api/user/sessions/${one!.id}`);
      await loadDevices();
      return what === 'devices' ? 'Every other browser was signed out.' : `${one!.device} was signed out.`;
    });
  }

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

  function savePin(to: string | null) {
    act('pin', async () => {
      await put('/api/user/pin', { pin: to, password: pinPassword });
      pinSet = to !== null;
      return to === null ? 'The PIN is gone.' : 'Saved. Whoever switches to your account in a browser where you are signed in has to give the PIN.';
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

  async function makeCodes(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    notes = {};
    try {
      const made = await post<User & { recovery_codes: string[] }>('/api/user/2fa/recovery-codes', { password: offPassword, code: offCode });
      [user, newCodes, offPassword, offCode] = [made, made.recovery_codes, '', ''];
    } catch (e) {
      notes.twofa = { ok: false, text: message(e), fields: e instanceof ApiError ? e.fields : {} };
    } finally {
      busy = false;
    }
  }

  async function enabled() {
    await load();
    done('Two-factor sign-in is on. You will need a code each time you sign in.');
  }
</script>

<h1>Account</h1>

{#if loadError}
  <LoadError text={loadError} />
{:else if !user}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <Tabs {tabs} bind:active={tab} label="Account" />
  <div class="user-page" role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`}>
    {#if tab === 'account'}
      <section class="card rows">
        <div class="row">
          <div><span class="label">Username</span><strong>{user.username}</strong></div>
          <button onclick={() => openModal('name')}>Change</button>
        </div>
        <div class="row">
          <div><span class="label">Colour and picture</span><Who name={user.username} /></div>
          <button aria-label="Change your colour and picture" onclick={pickLook}>Change</button>
        </div>
        <div class="row">
          <div><span class="label">Password</span><span class="muted">••••••••</span></div>
          <button onclick={() => openModal('password')}>Change</button>
        </div>
        <div class="row"><!-- AUTH-15 -->
          <div><span class="label">PIN</span><span class="muted">{pinSet ? 'Asked for when someone switches to your account' : 'None. On a shared device, anyone can switch to your account'}</span></div>
          <button aria-label={pinSet ? 'Change your PIN' : 'Set a PIN'} onclick={() => openModal('pin')}>{pinSet ? 'Change' : 'Set'}</button>
        </div>
      </section>
      <section class="card rows">
        <div class="row">
          <div><strong>Text size</strong><span class="muted small">Makes everything larger, in this browser only.</span></div>
          <select aria-label="Text size" bind:value={textSize} onchange={() => setTextSize(textSize)}>{#each textSizes as [v, name] (v)}<option value={v}>{name}</option>{/each}</select>
        </div>
      </section>
      {#if canTraceless()}
        <section class="card rows">
          <div class="row"><!-- WATCH-67 -->
            <div><strong>Without a trace</strong><span class="muted small">What plays in this browser isn't kept: not in your history, not where you were, not in what is suggested to you. For when someone else uses your account. It goes off by itself after 12 hours.</span></div>
            <button type="button" aria-pressed={traceless()} aria-label={`Without a trace: ${traceless() ? 'turn off' : 'turn on'}`} onclick={() => setTraceless(!traceless())}>{traceless() ? 'Turn off' : 'Turn on'}</button>
          </div>
        </section>
      {/if}
      <section class="card rows"><AccountData /></section><!-- USERS-45 -->
      <section class="card"><ShowThumbs /></section><!-- MEDIA-93 -->
      <section class="card rows"><ListenBrainz /></section><!-- PLAY-54 -->
      <section class="card rows"><RemoteToggle /></section>
      <InstallApp always /><!-- UI-83 -->
      <PushToggle choices /><!-- REQ-17 -->
    {:else if tab === 'news'}
      <section class="card"><NewsList news={newsFor(session.role === 'admin')} /></section><!-- UPD-03 -->
    {:else if tab === 'passkeys'}
      <p class="muted">Sign in with your fingerprint, face or the PIN of your device. A passkey stands in for your password and the two-factor code, and works only at the address it was made for.</p>
      {#if cant}<p class="note">{cant}</p>{/if}
      <section class="card rows">
        {#each passkeys ?? [] as p (p.id)}
          <div class="row">
            <div><strong>{p.name}</strong><span class="muted small">For {p.host} · added {date(p.created_at)} · {p.last_used_at ? `used ${seen(p.last_used_at)}` : 'not used yet'}</span></div>
            <button class="danger" aria-label={`Remove the passkey ${p.name}`} onclick={() => { passkey = p; openModal('passkey-off'); }}>Remove</button>
          </div>
        {/each}
        <div class="row">
          <div><span class="muted">{!passkeys ? 'Loading…' : passkeys.length ? '' : 'None yet.'}</span></div>
          <button class="primary" disabled={!!cant || !passkeys} onclick={() => openModal('passkey')}>Add a passkey</button>
        </div>
      </section>
    {:else if tab === 'devices'}
      <p class="muted">Where you are signed in. Signed out here, a browser asks for your password again.</p>
      <section class="card rows">
        {#each devices ?? [] as d (d.id)}
          <div class="row">
            <div><span><strong>{d.device}</strong>{#if d.current}{' '}<span class="badge good">This browser</span>{/if}</span>
              <span class="muted small">{[d.address, `here ${seen(d.last_seen_at)}`, `signed in ${date(d.created_at)}`].filter(Boolean).join(' · ')}</span></div>
            {#if !d.current}<button aria-label={`Sign out ${d.device}`} onclick={() => { device = d; openModal('device'); }}>Sign out</button>{/if}
          </div>
        {/each}
        <div class="row">
          <div><strong>A TV</strong><span class="muted small">Sign in there without typing your password: it shows a code to enter here.</span></div>
          <button onclick={() => navigate('/tv')}>Sign in on a TV</button>
        </div>
        <div class="row">
          <div><span class="muted small">{devices ? 'Signs out all but this browser, also those that signed in before this list was kept.' : 'Loading…'}</span></div>
          <button class="danger" onclick={() => openModal('devices')}>Sign out the others</button>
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
        {#if user.two_factor_enabled}
          <div class="row">
            <div>
              <span class="label">Recovery codes</span>
              <span><span class={['badge', user.recovery_codes_left > 2 ? 'good' : 'warn']}>{user.recovery_codes_left} left</span> For when you don't have your phone. Each signs you in once.</span>
            </div>
            <button onclick={() => openModal('twofa-codes')}>Make new ones</button>
          </div>
        {/if}
      </section>
    {/if}
  </div>
{/if}

<Modal bind:open={() => modal !== '', (v) => { if (!v) { if (modal === 'twofa-on') load(); modal = ''; } }} title={modal ? titles[modal] : ''}>
  {#if modal === 'look'}
    <form onsubmit={saveLook}>
      <p class="preview"><Who name={user!.username} as={chosen} /></p>
      <fieldset class="looks"><legend>Colour</legend>
        {#each ['', ...Object.keys(colours)] as c (c)}<label title={c || 'By your name'}><input type="radio" name="colour" value={c} bind:group={chosen.colour} aria-label={c || 'By your name'} /><Who bare name={user!.username} as={{ colour: c, icon: '' }} /></label>{/each}
      </fieldset>
      <fieldset class="looks"><legend>Picture</legend>
        {#each ['', ...Object.keys(pictures)] as p (p)}<label title={p || 'Your first letter'}><input type="radio" name="picture" value={p} bind:group={chosen.icon} aria-label={p || 'Your first letter'} /><Who bare name={user!.username} as={{ colour: chosen.colour, icon: p }} /></label>{/each}
      </fieldset>
      {#if notes.look}<p class="error small" role="alert">{notes.look.text}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (modal = '')}>Cancel</button>
        <button class="primary" disabled={busy}>Save</button>
      </div>
    </form>
  {:else if modal === 'name'}
    <form onsubmit={changeName}>
      <label>New username <input bind:value={newName} autocomplete="username" minlength="3" maxlength="64" required /></label>
      {#if fieldError('name', 'username')}<p class="error small">{fieldError('name', 'username')}</p>{/if}
      <PasswordField label="Password" bind:value={namePassword} autocomplete="current-password" />
      {#if fieldError('name', 'password')}<p class="error small">{fieldError('name', 'password')}</p>{/if}
      {#if notes.name && !notes.name.fields?.username && !notes.name.fields?.password}<p class="error small" role="alert">{notes.name.text}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (modal = '')}>Cancel</button>
        <button class="primary" disabled={busy || newName.trim() === user?.username || newName.trim().length < 3}>Change username</button>
      </div>
    </form>
  {:else if modal === 'pin'}
    <form onsubmit={(e) => { e.preventDefault(); savePin(pin); }}>
      <p class="small muted">For a TV or tablet that more people use: after Switch account, your account opens only with this PIN. It never replaces your password when signing in.</p>
      <label>New PIN, 4 to 8 digits <input type="password" inputmode="numeric" pattern={'[0-9]{4,8}'} title="4 to 8 digits" autocomplete="off" maxlength="8" bind:value={pin} /></label>
      {#if fieldError('pin', 'pin')}<p class="error small">{fieldError('pin', 'pin')}</p>{/if}
      <PasswordField label="Your password" bind:value={pinPassword} autocomplete="current-password" />
      {#if fieldError('pin', 'password')}<p class="error small">{fieldError('pin', 'password')}</p>{/if}
      {#if notes.pin && !notes.pin.fields?.pin && !notes.pin.fields?.password}<p class="error small" role="alert">{notes.pin.text}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (modal = '')}>Cancel</button>
        {#if pinSet}<button type="button" class="danger" disabled={busy || !pinPassword} onclick={() => savePin(null)}>Remove the PIN</button>{/if}
        <button class="primary" disabled={busy || pin.length < 4 || !pinPassword}>Save</button>
      </div>
    </form>
  {:else if modal === 'password'}
    <form onsubmit={changePassword}>
      <PasswordField label="Current password" bind:value={currentPassword} autocomplete="current-password" />
      {#if fieldError('password', 'current_password')}<p class="error small">{fieldError('password', 'current_password')}</p>{/if}
      <PasswordField label="New password" bind:value={newPassword} autocomplete="new-password" minlength={8} />
      {#if fieldError('password', 'new_password')}<p class="error small">{fieldError('password', 'new_password')}</p>{/if}
      <PasswordField label="Confirm new password" bind:value={confirmPassword} autocomplete="new-password" />
      {#if notes.password && !notes.password.fields?.current_password && !notes.password.fields?.new_password}<p class="error small" role="alert">{notes.password.text}</p>{/if}
      <p class="small muted">Other signed-in browsers are signed out when the password changes.</p>
      <div class="actions">
        <button type="button" onclick={() => (modal = '')}>Cancel</button>
        <button class="primary" disabled={busy || newPassword.length < 8}>Change password</button>
      </div>
    </form>
  {:else if modal === 'passkey'}
    <form onsubmit={submitPasskey}>
      <label>Name, to know it by <input bind:value={passkeyName} maxlength="60" placeholder="My phone" /></label>
      <PasswordField label="Password" bind:value={passkeyPassword} autocomplete="current-password" />
      {#if fieldError('passkey', 'password')}<p class="error small">{fieldError('passkey', 'password')}</p>{/if}
      {#if notes.passkey && !notes.passkey.fields?.password}<p class="error small" role="alert">{notes.passkey.text}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (modal = '')}>Cancel</button>
        <button class="primary" disabled={busy || !passkeyPassword}>Add a passkey</button>
      </div>
    </form>
  {:else if modal === 'passkey-off' || modal === 'device' || modal === 'devices'}
    <form onsubmit={confirm}>
      {#if modal === 'passkey-off'}<p>Remove <strong>{passkey?.name}</strong>? It can't sign in here any more. Delete it on the device or in the password manager too.</p>
      {:else if modal === 'device'}<p>Sign out <strong>{device?.device}</strong>{device?.address ? ` at ${device.address}` : ''}?</p>
      {:else}<p>Sign out every browser but this one?</p>{/if}
      {#if notes.confirm}<p class="error small" role="alert">{notes.confirm.text}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (modal = '')}>Cancel</button>
        <button class="danger" disabled={busy}>{modal === 'passkey-off' ? 'Remove' : 'Sign out'}</button>
      </div>
    </form>
  {:else if modal === 'twofa-on'}
    <TwoFactorSetup autostart ondone={enabled} oncancel={() => (modal = '')} />
  {:else if modal === 'twofa-codes' && newCodes.length}
    <RecoveryCodes codes={newCodes} ondone={() => (modal = '')} />
  {:else if modal === 'twofa-off' || modal === 'twofa-codes'}
    <form onsubmit={modal === 'twofa-off' ? disable : makeCodes}>
      <p class="small muted">Enter your password and a current code from your authenticator app, or a recovery code.{#if modal === 'twofa-codes' && user?.recovery_codes_left}{' '}The codes you have now stop working.{/if}</p>
      <PasswordField label="Password" bind:value={offPassword} autocomplete="current-password" />
      {#if fieldError('twofa', 'password')}<p class="error small">{fieldError('twofa', 'password')}</p>{/if}
      <label>Code <input bind:value={offCode} autocomplete="one-time-code" spellcheck="false" maxlength="20" required /></label>
      {#if fieldError('twofa', 'code')}<p class="error small">{fieldError('twofa', 'code')}</p>{/if}
      {#if notes.twofa && !notes.twofa.fields?.password && !notes.twofa.fields?.code}<p class="error small" role="alert">{notes.twofa.text}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (modal = '')}>Cancel</button>
        {#if modal === 'twofa-off'}<button class="danger" disabled={busy}>Turn off</button>{:else}<button class="primary" disabled={busy}>Make new codes</button>{/if}
      </div>
    </form>
  {/if}
</Modal>

<style>
  .user-page { display: grid; gap: 1rem; max-width: 40rem; }
  .rows { padding: 0 1.25rem; }
  .row { display: flex; align-items: center; justify-content: space-between; gap: 1rem; padding: 1rem 0; }
  .row + .row { border-top: 1px solid var(--border); }
  .row > div { display: flex; flex-direction: column; gap: 0.2rem; }
  .row > button { flex: none; }
  .preview { font-size: 1.4rem; margin: 0; }
  .looks { display: flex; flex-wrap: wrap; gap: 0.25rem; border: 0; margin: 0; padding: 0; }
  .looks label { position: relative; display: grid; place-items: center; width: 2.75rem; height: 2.75rem; border-radius: var(--radius-sm); font-size: 1.25rem; cursor: pointer; }
  .looks input { position: absolute; inset: 0; width: 100%; height: 100%; margin: 0; opacity: 0; cursor: pointer; }
  .looks label:has(:checked) { box-shadow: inset 0 0 0 2px var(--accent); }
  .looks label:has(:focus-visible) { outline: 2px solid var(--accent); outline-offset: 2px; }
  .label { color: var(--muted); font-size: 0.85rem; font-weight: 500; }
</style>
