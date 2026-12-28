<script lang="ts">
  import { lasts } from '../../lib/media';

  // MEDIA-41, PLAY-39: the hours of each month of a year; seconds, January first.
  // href, what: PLAY-53, MEDIA-110: where a month with something leads, and what to call that.
  let { months, href, what }: { months: number[]; href: (month: number) => string; what: string } = $props();
  const time = (seconds: number) => lasts(Math.round(seconds / 60)) ?? (seconds > 0 ? 'under a minute' : 'nothing');
  const hours = (seconds: number) => (seconds > 0 && seconds < 1800 ? '<1' : String(Math.round(seconds / 3600)));
  const most = $derived(Math.max(1, ...months));
  const name = (month: number, style: 'short' | 'long') => new Date(2000, month, 1).toLocaleDateString(undefined, { month: style });
</script>

<section class="card">
  <h2>Hours by month</h2>
  <ol>
    {#each months as seconds, m (m)}
      <li title={`${name(m, 'long')}: ${time(seconds)}`}>
        <svelte:element this={seconds > 0 ? 'a' : 'span'} class="month" href={seconds > 0 ? href(m) : undefined} aria-label={seconds > 0 ? `${what} ${name(m, 'long')}: ${time(seconds)}` : undefined}>
          <span class="room" aria-hidden="true"><span class="column" style:height={`${(seconds / most) * 100}%`}></span></span>
          <span class="muted">{name(m, 'short')}</span><strong>{hours(seconds)}</strong>
        </svelte:element>
      </li>
    {/each}
  </ol>
</section>

<style>
  section { margin-top: 1rem; }
  h2 { margin: 0 0 0.75rem; font-size: 1rem; }
  ol { list-style: none; margin: 0; padding: 0; display: grid; grid-template-columns: repeat(12, minmax(0, 1fr)); gap: 0.25rem; max-width: 50rem; }
  .month { color: inherit; text-decoration: none; display: grid; justify-items: center; gap: 0.1rem; font-size: 0.75rem; font-variant-numeric: tabular-nums; }
  .room { display: flex; align-items: flex-end; justify-content: center; width: 100%; height: 8rem; border-bottom: 1px solid var(--border); }
  @media not ((hover: none) and (pointer: coarse)) { a:hover strong { color: var(--accent); } }
  .column { width: min(1.5rem, 80%); border-radius: 4px 4px 0 0; background: var(--accent); }
  @media (max-width: 480px) { .month { font-size: 0.65rem; } }
</style>
