<script lang="ts">
  import SignInForm from '../components/SignInForm.svelte';
  import { startAfresh } from '../lib/session.svelte';
</script>

<main class="center">
  <div class="card narrow">
    <h1>Sign in</h1>
    <SignInForm onin={() => startAfresh()} /><!-- USERS-24; App.svelte then goes back to the page asked for (UI-49) -->
  </div>
</main>
