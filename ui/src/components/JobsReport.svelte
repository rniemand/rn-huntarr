<script lang="ts">
  import { get, message } from '../lib/api';
  import { fileName, jobLabel, pageOf, type EncodeJob } from '../lib/encoding.svelte';
  import { bytes } from '../lib/sabnzbd';
  import Count from './Count.svelte';
  import KeptOriginals from './KeptOriginals.svelte';
  import LoadError from './LoadError.svelte';

  // ENC-16: what the jobs did, of all time or lately, from the sizes logged as each ran. Loaded each time the tab opens.
  interface Kind { kind: 'music' | 'episodes' | 'movies' | 'subtitles' | 'audio' | 'container'; files: number; failed: number; tracks: number; size_before: number; size_after: number }
  interface Report { kinds: Kind[]; backups: number; backup_size: number; biggest: EncodeJob[]; failures: { message: string | null; files: number }[] }
  /** Shows the failed jobs in History. */
  let { onfailed }: { onfailed: () => void } = $props();

  const names: Record<Kind['kind'], string> = { music: 'Music encoded', episodes: 'Episodes encoded', movies: 'Movies encoded', subtitles: 'Subtitles removed', audio: 'Audio tracks removed', container: 'Files converted' };
  const periods = [[0, 'All time'], [7, 'Last 7 days'], [30, 'Last 30 days'], [365, 'Last 12 months']] as const;
  let days = $state(0);
  let report = $state.raw<Report | null>(null);
  let error = $state('');
  let tries = $state(0);
  let request = 0;
  $effect(() => {
    void tries;
    const mine = ++request; // a slow answer for another period doesn't overwrite a newer one
    get<Report>(`/api/encoding/report?days=${days}`).then((r) => mine === request && ([report, error] = [r, ''])).catch((e) => mine === request && (error = message(e)));
  });

  const sum = (kinds: Kind[], of: (k: Kind) => number) => kinds.reduce((n, k) => n + of(k), 0);
  const isCopy = (k: Kind) => k.kind === 'episodes' || k.kind === 'movies'; // beside the original: it frees nothing
  const kinds = $derived(report?.kinds ?? []);
  const freed = $derived(sum(kinds.filter((k) => !isCopy(k)), (k) => k.size_before - k.size_after));
  const copies = $derived(kinds.filter(isCopy));
  const failed = $derived(sum(kinds, (k) => k.failed));
  const tracks = (kind: Kind['kind']) => kinds.find((k) => k.kind === kind)?.tracks ?? 0;
  const change = (before: number, after: number) => (before === 0 ? '—' : `${bytes(Math.abs(before - after))} ${after > before ? 'bigger' : 'smaller'} (${Math.round((Math.abs(before - after) / before) * 1000) / 10}%)`);
</script>

<div class="section-head">
  <select aria-label="Period" bind:value={days}>{#each periods as [n, label] (n)}<option value={n}>{label}</option>{/each}</select>
</div>
{#if error}<LoadError small text={error} retry={() => { tries++; }} />{/if}
{#if !report}
  {#if !error}<div class="skeleton" role="status" aria-label="Loading"></div>{/if}
{:else if !kinds.length}
  <section class="card"><p class="muted small">No finished jobs{days ? ' in this period' : ' yet'}.</p></section>
{:else}
  <dl class="summary" aria-label="Jobs in numbers">
    <div class={freed < 0 ? 'warn' : 'good'} title="From encoding music and removing subtitles and audio"><dt>{freed < 0 ? 'Space added' : 'Space saved'}</dt><dd>{bytes(Math.abs(freed))}</dd></div>
    <div title="Files that went well"><dt>Files done</dt><dd><Count n={sum(kinds, (k) => k.files)} /></dd></div>
    {#if tracks('subtitles')}<div title="Subtitles removed in languages you don't keep"><dt>Subtitles removed</dt><dd><Count n={tracks('subtitles')} /></dd></div>{/if}
    {#if tracks('audio')}<div title="Audio tracks removed in languages you don't keep"><dt>Audio removed</dt><dd><Count n={tracks('audio')} /></dd></div>{/if}
    {#if copies.length}<div class="quiet" title="Encoded episodes and movies are copies beside the originals"><dt>Video copies</dt><dd>{bytes(sum(copies, (k) => k.size_after))}</dd></div>{/if}
    {#if report.backups}<div class="quiet" title="Music originals kept in the backup folder"><dt>Backups</dt><dd>{bytes(report.backup_size)}</dd></div>{/if}
    <div class={failed ? 'bad' : 'quiet'} title="Failed jobs still in History">
      <dt>{#if failed}<button type="button" onclick={onfailed}>Failed</button>{:else}Failed{/if}</dt><dd><Count n={failed} /></dd></div>
  </dl>
  <KeptOriginals />

  <section class="card">
    <h2>By kind of job</h2>
    <div class="table-wrap"><table class="small stack">
      <thead><tr><th>Job</th><th class="num">Done</th><th class="num">Failed</th><th class="num">Before</th><th class="num">After</th><th>Change</th></tr></thead>
      <tbody>
        {#each kinds as k (k.kind)}
          <tr>
            <td class="primary">{names[k.kind]}</td>
            <td class="num" data-label="Done"><Count n={k.files} /></td>
            <td class="num" data-label="Failed"><Count n={k.failed} /></td>
            <td class="num" data-label="Before">{bytes(k.size_before)}</td>
            <td class="num" data-label="After">{bytes(k.size_after)}</td>
            <td>{change(k.size_before, k.size_after)}</td>
          </tr>
        {/each}
      </tbody>
    </table></div>
    <p class="muted small">Sizes are those logged as each job ran. Restored files don't count. Originals kept after a removal or conversion still use their space.
      {#if copies.length}Encoded episodes and movies are copies beside the originals, so they use space rather than save it.{/if}
      {#if report.backups}Backups of music still use their space until you delete them.{/if}</p>
  </section>

  {#if report.biggest.length}
    <section class="card">
      <h2>Biggest savings</h2>
      <div class="table-wrap"><table class="small stack">
        <thead><tr><th>File</th><th>Job</th><th>Saved</th></tr></thead>
        <tbody>
          {#each report.biggest as j (j.id)}
            <tr><td class="primary name"><a href={pageOf(j)} title="Open it in the library">{fileName(j.output_path ?? j.source_path)}</a></td><td class="muted">{jobLabel(j)}</td>
              <td>{change(j.size_before ?? 0, j.size_after ?? 0)}</td></tr>
          {/each}
        </tbody>
      </table></div>
    </section>
  {/if}

  {#if report.failures.length}
    <section class="card">
      <h2>Why jobs failed</h2>
      <div class="table-wrap"><table class="small stack">
        <thead><tr><th>Reason</th><th class="num">Files</th></tr></thead>
        <tbody>
          {#each report.failures as f, i (i)}<tr><td class="primary name">{f.message ?? 'Unknown'}</td><td class="num" data-label="Files"><Count n={f.files} /></td></tr>{/each}
        </tbody>
      </table></div>
      <div class="actions"><button type="button" onclick={onfailed}>Show them in History</button></div>
    </section>
  {/if}
{/if}

<style>
  section, dl { margin-bottom: 1rem; }
  h2 { margin: 0 0 0.5rem; }
  .section-head select { width: auto; }
  .name { overflow-wrap: anywhere; }
</style>
