<script lang="ts">
  import { get, message, post } from '../../lib/api';
  import { askFor } from '../../lib/requests.svelte';
  import type { MissingFilm } from '../../lib/media';
  import { session } from '../../lib/session.svelte';
  import { toast } from '../../lib/toast.svelte';
  import Modal from '../Modal.svelte';
  import MediaRow from './MediaRow.svelte';

  // MEDIA-46: films that aren't here, to ask for or, as an admin, to add.
  let { films, title }: { films: MissingFilm[]; title: string } = $props();
  const admin = session.role === 'admin';
  let done = $state<Record<number, string>>({});
  let working = $state<number | null>(null);
  const named = (f: MissingFilm) => (f.year ? `${f.title} (${f.year})` : f.title);

  async function run(f: MissingFilm, what: () => Promise<string>, text: string) {
    working = f.key;
    try {
      toast(await what());
      done[f.key] = text;
      adding = null;
    } catch (e) {
      toast(message(e), false);
    } finally {
      working = null;
    }
  }

  // Adding starts with what was chosen last on Discover and Search
  let adding = $state<MissingFilm | null>(null);
  interface Choices { profiles: { id: number; name: string }[]; root_folders: string[] }
  let choices = $state<Choices | null>(null);
  let profile = $state(0);
  let folder = $state('');
  async function choose(f: MissingFilm) {
    [adding, choices] = [f, null];
    try {
      const got = await get<Choices>(`/api/instances/${f.instance_id}/lookup?term=tmdb:${f.key}`);
      if (adding !== f) return;
      const last = (() => { try { return JSON.parse(localStorage.getItem(`rn-huntarr.home.discover.${f.instance_id}`) ?? '{}') ?? {}; } catch { return {}; } })();
      profile = (got.profiles.find((p) => p.id === last.profile) ?? got.profiles[0])?.id ?? 0;
      folder = got.root_folders.includes(last.folder) ? last.folder : (got.root_folders[0] ?? '');
      choices = got;
    } catch (e) {
      toast(message(e), false);
      if (adding === f) adding = null;
    }
  }
  const add = (f: MissingFilm) => run(f, async () => {
    await post(`/api/instances/${f.instance_id}/discover/${f.key}/add`, { quality_profile_id: profile, root_folder: folder || null });
    return `Added ${named(f)}: it is being searched for.`;
  }, 'Added');
</script>

<MediaRow {title} list={films} key={(f) => String(f.key)}>
  {#snippet card(f)}
    <div class="film">
      <a href={`https://www.themoviedb.org/movie/${f.key}`} target="_blank" rel="noopener noreferrer" aria-label={`${named(f)} on TMDB`}>
        {#if f.poster}<img src={f.poster} alt="" loading="lazy" onerror={(e) => (e.currentTarget as HTMLElement).remove()} />{/if}
      </a>
      <span class="name" title={f.title}>{f.title}</span>
      <span class="muted small">{f.year || ''}</span>
      {#if done[f.key] ?? f.asked}<span class="badge good">{done[f.key] ?? 'Requested'}</span>
      {:else if admin}<button type="button" disabled={working !== null} aria-label={`Add ${named(f)}`} onclick={() => choose(f)}>Add</button>
      {:else}<button type="button" disabled={working !== null} aria-label={`Request ${named(f)}`} onclick={() => run(f, () => askFor(f.instance_id, f.key, named(f)), 'Requested')}>Request</button>{/if}
    </div>
  {/snippet}
</MediaRow>

{#if adding}
  {@const film = adding}
  <Modal bind:open={() => adding !== null, (v) => { if (!v) adding = null; }} title={`Add ${named(film)}`}>
    {#if !choices}
      <p role="status"><span class="spinner"></span> Loading…</p>
    {:else}
      <form onsubmit={(e) => { e.preventDefault(); void add(film); }}>
        <label>Quality profile<select bind:value={profile}>{#each choices.profiles as p (p.id)}<option value={p.id}>{p.name}</option>{/each}</select></label>
        {#if choices.root_folders.length > 1}<label>Root folder<select bind:value={folder}>{#each choices.root_folders as f (f)}<option value={f}>{f}</option>{/each}</select></label>{/if}
        <div class="actions">
          <button type="button" onclick={() => (adding = null)}>Cancel</button>
          <button class="primary" disabled={!profile || working !== null}>{working !== null ? 'Adding…' : 'Add and search'}</button>
        </div>
      </form>
    {/if}
  </Modal>
{/if}

<style>
  .film { display: flex; flex-direction: column; align-items: flex-start; gap: 0.2rem; min-width: 0; }
  a { display: block; width: 100%; aspect-ratio: 2 / 3; overflow: hidden; background: var(--panel-2); border: 1px solid var(--border); border-radius: var(--radius-sm); }
  img { width: 100%; height: 100%; object-fit: cover; display: block; opacity: 0.6; }
  .name { max-width: 100%; font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
</style>
