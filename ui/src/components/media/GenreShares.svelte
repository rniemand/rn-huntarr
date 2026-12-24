<script lang="ts">
  import { lasts } from '../../lib/media';

  // MEDIA-41, PLAY-39: how long each genre was watched or heard, the longest first.
  let { genres, note }: { genres: { name: string; seconds: number }[]; note: string } = $props();
  const time = (seconds: number) => lasts(Math.round(seconds / 60)) ?? (seconds > 0 ? 'under a minute' : 'nothing');
</script>

{#if genres.length}
  <section class="card">
    <h2>Genres</h2>
    <ol>
      {#each genres as g (g.name)}
        <li><span>{g.name}</span><span class="muted small">{time(g.seconds)}</span>
          <span class="line" aria-hidden="true"><span style:width={`${(g.seconds / Math.max(1, genres[0].seconds)) * 100}%`}></span></span></li>
      {/each}
    </ol>
    <p class="muted small">{note}</p>
  </section>
{/if}

<style>
  section { margin-top: 1rem; }
  h2 { margin: 0 0 0.75rem; font-size: 1rem; }
  ol { list-style: none; margin: 0; padding: 0; }
  li { display: flex; flex-wrap: wrap; justify-content: space-between; gap: 0.1rem 0.5rem; padding: 0.35rem 0; }
  .line { flex: 0 0 100%; height: 6px; }
  .line span { display: block; height: 100%; border-radius: 0 4px 4px 0; background: var(--accent); }
</style>
