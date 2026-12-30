<script lang="ts">
  import { onDestroy } from 'svelte';
  import { get, message, post } from '../lib/api';
  import { ago } from '../lib/cache.svelte';
  import { poller } from '../lib/poll';
  import { toast } from '../lib/toast.svelte';
  import LoadError from './LoadError.svelte';
  import Count from './Count.svelte';

  // ENC-28: what RnHuntarr does by itself on a timer: when each job last ran, how that went and when it runs next.
  interface Job {
    id: string; name: string; description: string; every_seconds: number; setting: string | null; enabled: boolean; running: boolean;
    finished_at: string | null; seconds: number | null; failed: boolean; error: string | null; error_at: string | null;
    next_at: string | null; done: number | null; total: number | null;
  }
  let jobs = $state.raw<Job[] | null>(null);
  let error = $state('');
  let now = $state(Date.now());
  const poll = poller(() => get<Job[]>('/api/system/jobs').then((j) => ([jobs, error, now] = [j, '', Date.now()])).catch((e) => (error = message(e))), 3000);
  onDestroy(poll.start());

  // ENC-46
  async function runNow(j: Job) {
    try {
      await post(`/api/system/jobs/${j.id}/run`);
      toast(`${j.name} started.`);
    } catch (e) {
      toast(message(e), false);
    }
    void poll.run();
  }

  const since = (iso: string) => ago(Math.max(0, (now - Date.parse(iso)) / 1000));
  const exact = (iso: string) => new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'medium' });
  const took = (s: number) => (s < 1 ? 'under a second' : ago(s));
  const next = (j: Job) => (!j.enabled || j.running ? '' : j.next_at && Date.parse(j.next_at) > now ? `in ${ago((Date.parse(j.next_at) - now) / 1000)}` : 'soon');
  const status = (j: Job) => (!j.enabled ? ['muted', 'Off'] : j.running ? ['warn', 'Running'] : j.failed ? ['bad', 'Problem'] : j.finished_at ? ['good', 'OK'] : ['muted', 'Not run yet']);
</script>

{#if error}<LoadError text={error} retry={poll.run} />{/if}
{#if !jobs}
  {#if !error}<div class="skeleton" role="status" aria-label="Loading"></div>{/if}
{:else}
  <section class="card">
    <p class="muted small">What RnHuntarr does by itself, since it last started. Encodes and track removals are in the Queue tab; hunts are on <a href="/">Home</a>.</p>
    <div class="table-wrap">
      <table class="small stack">
        <thead><tr><th>Job</th><th>State</th><th>Every</th><th>Last run</th><th>Next run</th><th></th></tr></thead>
        <tbody>
          {#each jobs as j (j.id)}
            {@const [tone, text] = status(j)}
            <tr>
              <td class="primary">{j.name}<span class="muted what">{j.description}</span></td>
              <td class="full"><span class="badge {tone}">{text}</span>
                {#if !j.enabled}<span class="muted">Turned off with {j.setting}</span>
                {:else if j.running && j.total}<span class="muted"><Count n={j.done} /> of <Count n={j.total} /> {j.id === 'lyrics' ? 'songs' : 'titles'}</span>{/if}
                {#if j.error && j.error_at}<span class="muted what" title={exact(j.error_at)}>{j.failed ? '' : `Last problem ${since(j.error_at)} ago: `}{j.error}</span>{/if}</td>
              <td data-label="Every" class="keep">{ago(j.every_seconds)}</td>
              <td data-label="Last run">{#if j.finished_at && j.seconds !== null}<span title={exact(j.finished_at)}>{since(j.finished_at)} ago</span> <span class="muted keep">took {took(j.seconds)}</span>{/if}</td>
              <td data-label="Next run" class="keep">{#if next(j)}<span title={j.next_at ? exact(j.next_at) : undefined}>{next(j)}</span>{/if}</td>
              <td>{#if j.enabled && !j.running && j.every_seconds > 60}<div class="actions"><button type="button" class="small keep" aria-label={`Run ${j.name} now`} onclick={() => runNow(j)}>Run now</button></div>{/if}</td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  </section>
{/if}

<style>
  section { margin-bottom: 1rem; }
  section > p { margin-top: 0; }
  .keep { white-space: nowrap; }
  .what { display: block; font-weight: 400; overflow-wrap: anywhere; }
</style>
