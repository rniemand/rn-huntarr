<script lang="ts">
  import { get } from '../../lib/api';
  import type { Hit, HitKind, RequestHit } from '../../lib/requests.svelte';
  import MediaRow from './MediaRow.svelte';

  // REQ-21: what is popular and isn't here. An extra: without an answer there is no row. Those asked for stay, marked, until the next visit.
  let { kinds, working, from, onask }: { kinds: HitKind[]; from: (kind: HitKind) => string; working: boolean; onask: (hit: Hit) => void } = $props();
  const names = { movie: 'Movies you could ask for', show: 'Shows like the ones here', artist: 'Artists like the ones here', album: '' };
  let rows = $state<Partial<Record<HitKind, Hit[]>>>({});
  $effect(() => {
    for (const kind of kinds) if (kind !== 'album')
      get<{ instance_id: string; results: RequestHit[] }>(`/api/media/requests/suggestions?kind=${kind}${from(kind)}`)
        .then(({ instance_id, results }) => void (rows[kind] = results.map((hit) => ({ ...hit, kind, instance_id })))).catch(() => {});
  });
  const named = (h: Hit) => (h.year ? `${h.title} (${h.year})` : h.title);
  const key = (h: Hit) => h.mbid ?? String(h.tmdb ?? h.key);
</script>

{#each kinds as kind (kind)}
  <MediaRow title={names[kind]} list={rows[kind] ?? []} {key}>
    {#snippet card(h)}
      <div class="one">
        <span class="art" class:square={kind === 'artist'}>{#if h.poster}<img src={h.poster.replace('/t/p/w92/', '/t/p/w185/')} alt="" loading="lazy" />{/if}</span>
        <span class="name" title={h.title}>{h.title}</span>
        <span class="muted small about" title={kind === 'artist' ? h.overview : undefined}>{kind === 'artist' ? (h.overview ?? '') : (h.year ?? '')}</span>
        {#if h.requested}<span class="badge good">Requested</span>
        {:else}<button type="button" disabled={working} aria-label={`Request ${named(h)}`} onclick={() => onask(h)}>Request</button>{/if}
      </div>
    {/snippet}
  </MediaRow>
{/each}

<style>
  .one { display: flex; flex-direction: column; align-items: flex-start; gap: 0.2rem; min-width: 0; }
  .art { width: 100%; aspect-ratio: 2 / 3; overflow: hidden; background: var(--panel-2); border: 1px solid var(--border); border-radius: var(--radius-sm); }
  .square { aspect-ratio: 1; }
  img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .name, .about { max-width: 100%; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .name { font-weight: 600; }
</style>
