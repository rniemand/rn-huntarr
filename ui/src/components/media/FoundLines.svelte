<script lang="ts">
  import { get } from '../../lib/api';
  import { clock } from '../../lib/scrub.svelte';
  import TvButton from '../TvButton.svelte';

  // MEDIA-78: the scenes where the text is said. Nothing while the setting is off.
  let { text, count = $bindable(0), busy = $bindable(false) }: { text: string; count?: number; busy?: boolean } = $props();
  interface Scene { app: 'sonarr' | 'radarr'; instance_id: string; media_id: number; item_id: number; title: string; detail: string | null; poster: string | null; moments: { at: number; text: string }[] }
  let scenes = $state.raw<Scene[]>([]);
  $effect(() => {
    const q = text.trim();
    if (!/\S\s+\S/.test(q)) return void ([scenes, busy] = [[], false]); // one word is said everywhere
    let stale = false;
    busy = true;
    const timer = setTimeout(() => get<Scene[]>(`/api/media/lines?q=${encodeURIComponent(q)}`).catch(() => []).then((read) => { if (!stale) [scenes, busy] = [read, false]; }), 500);
    return () => { stale = true; clearTimeout(timer); };
  });
  $effect(() => void (count = scenes.length));
</script>

{#if scenes.length}
  <h2>Said in</h2>
  <ul>
    {#each scenes as s (`${s.instance_id}/${s.item_id}`)}
      <li>
        <a href={`/media/${s.app === 'radarr' ? 'movie' : 'show'}/${s.instance_id}/${s.media_id}`} tabindex="-1" aria-hidden="true">{#if s.poster}<img src={s.poster} alt="" loading="lazy" />{:else}<span class="blank"></span>{/if}</a>
        <div class="what">
          <strong>{s.title}{#if s.detail}{' '}<span class="muted">{s.detail}</span>{/if}</strong>
          {#each s.moments as m (m.at)}
            <div class="moment">
              <a href={`/watch/${s.app}/${s.instance_id}/${s.item_id}?at=${m.at}`} aria-label={`Play ${s.title} from ${clock(m.at)}: ${m.text}`}><span class="time">{clock(m.at)}</span> <q>{m.text}</q></a>
              <TvButton plain id={s.instance_id} item={s.item_id} series={s.app === 'sonarr' ? s.media_id : null} title={`${s.title} from ${clock(m.at)}`} position={m.at} />
            </div>
          {/each}
        </div>
      </li>
    {/each}
  </ul>
{/if}

<style>
  ul { display: grid; gap: 0.75rem; margin: 0 0 1.5rem; padding: 0; list-style: none; }
  li { display: grid; grid-template-columns: 3.5rem minmax(0, 1fr); gap: 0.9rem; }
  img, .blank { display: block; width: 100%; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); background: var(--panel-2); }
  .what { display: grid; align-content: start; gap: 0.2rem; }
  .moment { display: flex; align-items: center; justify-content: space-between; gap: 0.75rem; max-width: 60rem; }
  .moment a { min-width: 0; padding: 0.35rem 0; color: var(--text); overflow-wrap: anywhere; }
  .time { color: var(--accent); font-variant-numeric: tabular-nums; }
</style>
