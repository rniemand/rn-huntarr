<script lang="ts">
  import { get } from '../../lib/api';

  // MEDIA-60: actors and directors with the text as their name who are in something here. An extra: without TMDB there are none.
  let { text, count = $bindable(0), busy = $bindable(false) }: { text: string; count?: number; busy?: boolean } = $props();
  interface Person { id: number; name: string; picture: string | null; known: string | null; titles: number }
  let people = $state.raw<Person[]>([]);
  $effect(() => {
    const q = text.trim();
    if (q.length < 3) return void ([people, busy] = [[], false]);
    let stale = false;
    busy = true;
    const timer = setTimeout(() => get<Person[]>(`/api/media/people?q=${encodeURIComponent(q)}`).catch(() => []).then((read) => { if (!stale) [people, busy] = [read, false]; }), 400);
    return () => { stale = true; clearTimeout(timer); };
  });
  $effect(() => void (count = people.length));
</script>

{#if people.length}
  <h2>People</h2>
  <ul>
    {#each people as p (p.id)}
      <li><a href={`/media/person/${p.id}`}>
        {#if p.picture}<img src={p.picture} alt="" loading="lazy" />{:else}<span class="blank"></span>{/if}
        <span class="what"><strong>{p.name}</strong><span class="muted small">{[p.known === 'Directing' ? 'Director' : p.known === 'Acting' ? 'Actor' : null, `${p.titles} ${p.titles === 1 ? 'title' : 'titles'} here`].filter(Boolean).join(' · ')}</span></span>
      </a></li>
    {/each}
  </ul>
{/if}

<style>
  ul { list-style: none; display: grid; grid-template-columns: repeat(auto-fill, minmax(min(15rem, 100%), 1fr)); gap: 0.5rem 1rem; margin: 0 0 1.5rem; padding: 0; }
  a { display: flex; align-items: center; gap: 0.75rem; color: inherit; text-decoration: none; }
  img, .blank { flex: none; width: 3rem; aspect-ratio: 1; object-fit: cover; object-position: top; border-radius: 50%; background: var(--panel-2); }
  .what { display: grid; min-width: 0; overflow-wrap: anywhere; }
  @media not ((hover: none) and (pointer: coarse)) { a:hover strong { color: var(--accent); } }
</style>
