<script lang="ts">
  import { askInstall, install, notNow, onPhone, steps } from '../lib/install.svelte';

  // UI-83: on My Media's Home once, on a phone or tablet, until it is put away; `always`: on the Account page.
  let { always = false }: { always?: boolean } = $props();
  const how = $derived(install.here ? 'none' : steps());
  const shown = $derived(always ? !install.here && how !== 'none' : !install.later && onPhone() && !['none', 'https'].includes(how));
  const list: Partial<Record<ReturnType<typeof steps>, string[]>> = {
    ios: ['Tap the Share button (a square with an arrow pointing up; in some browsers it is behind the ••• menu).', 'Scroll down and tap “Add to Home Screen”.', 'Tap “Add”, then open RnHuntarr from your Home Screen and sign in there once.'],
    android: ['Tap the browser’s ⋮ menu.', 'Tap “Install app” or “Add to Home screen”.', 'Confirm, then open RnHuntarr from your Home screen.'],
    firefox: ['Tap Firefox’s ⋮ menu.', 'Tap “Install” or “Add app to Home screen”.', 'Confirm, then open RnHuntarr from your Home screen.'],
    samsung: ['Tap the ≡ menu at the bottom.', 'Tap “Add page to”, then “Home screen”.', 'Confirm, then open RnHuntarr from your Home screen.'],
    mac: ['In Safari’s menu bar, choose File → Add to Dock.', 'Click “Add”, then open RnHuntarr from the Dock.'],
    chrome: ['Click the install icon at the right end of the address bar, or look in the browser’s menu for “Install RnHuntarr”.', 'Confirm. RnHuntarr then opens in a window of its own.'],
  };
</script>

{#if shown}
  <section class="card" aria-labelledby="install-title">
    <h2 id="install-title">{onPhone() ? 'Put RnHuntarr on your Home Screen' : 'Install RnHuntarr as an app'}</h2>
    {#if how === 'https'}
      <p class="muted">Browsers only install an app from an https address. Open RnHuntarr at one to get messages, saved videos and saved songs on this device.</p>
    {:else}
      <p class="muted">It then opens like any other app, full screen.{#if isSecureContext}{' '}It can also send you messages, show how many are unread, and play what you saved without a connection.{/if}</p>
      {#if how === 'button'}
        <button type="button" class="primary" onclick={() => void askInstall().catch(() => {})}>Install</button>
      {:else}
        <ol>{#each list[how] ?? [] as step (step)}<li>{step}</li>{/each}</ol>
      {/if}
    {/if}
    {#if !always}<button type="button" onclick={notNow}>Not now</button>{/if}
  </section>
{/if}

<style>
  section { padding: 1rem 1.25rem; margin-bottom: 1.25rem; max-width: 45rem; }
  h2 { margin: 0 0 0.4rem; font-size: 1.1rem; }
  p { margin: 0 0 0.75rem; }
  ol { margin: 0 0 0.75rem; padding-left: 1.3rem; }
  li + li { margin-top: 0.3rem; }
</style>
