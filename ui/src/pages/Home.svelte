<script lang="ts">
  import { get, message } from '../lib/api';

  interface Status {
    instance_id: string;
    app: string;
    name: string;
    state: string;
    online: boolean | null;
    last_result: string | null;
  }

  let instances = $state<Status[] | null>(null);
  let error = $state('');

  get<Status[]>('/api/status')
    .then((s) => (instances = s))
    .catch((e) => (error = message(e)));
</script>

<h1>Home</h1>
{#if error}
  <p class="error">{error}</p>
{:else if instances === null}
  <p class="muted">Loading…</p>
{:else if instances.length === 0}
  <div class="card">
    <p>No instances yet.</p>
    <p class="muted">Add a Sonarr, Radarr, Lidarr or Readarr instance under <a href="/apps/sonarr">Apps</a>.</p>
  </div>
{:else}
  <div class="card">
    <table>
      <thead><tr><th>Instance</th><th>App</th><th>State</th><th>Last result</th></tr></thead>
      <tbody>
        {#each instances as i (i.instance_id)}
          <tr>
            <td>{i.name}</td>
            <td>{i.app}</td>
            <td>{i.state}{i.online === false ? ' (offline)' : ''}</td>
            <td class="muted">{i.last_result ?? '—'}</td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}
