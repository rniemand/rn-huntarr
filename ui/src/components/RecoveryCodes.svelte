<script lang="ts">
  import { copyText } from '../lib/toast.svelte';

  // AUTH-16: shown this once.
  let { codes, ondone }: { codes: string[]; ondone: () => void } = $props();
  let copied = $state(false);
  const file = $derived(`data:text/plain;charset=utf-8,${encodeURIComponent(`RnHuntarr recovery codes, each works once:\n\n${codes.join('\n')}\n`)}`);
</script>

<p class="small">Save these recovery codes somewhere other than your phone. Each signs you in once, in place of a code from your authenticator app. They aren't shown again.</p>
<ul class="codes" aria-label="Recovery codes">{#each codes as code (code)}<li><code>{code}</code></li>{/each}</ul>
<div class="actions">
  <button type="button" onclick={async () => (copied = await copyText(codes.join('\n'), 'Codes copied.'))}>{copied ? 'Copied' : 'Copy'}</button>
  <a class="icon-btn labelled" href={file} download="rn-huntarr-recovery-codes.txt">Download</a>
  <button type="button" class="primary" onclick={ondone}>I saved them</button>
</div>

<style>
  .codes { list-style: none; margin: 0.75rem 0; padding: 0; display: grid; grid-template-columns: repeat(auto-fit, minmax(9rem, 1fr)); gap: 0.4rem; }
</style>
