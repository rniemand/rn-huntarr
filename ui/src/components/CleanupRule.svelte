<script lang="ts">
  import { get, put, message, ApiError } from '../lib/api';
  import { keyOf, type CleanupTitle } from '../lib/cleanup';
  import { formatCount } from '../lib/count';
  import { date } from '../lib/library';
  import { bytes } from '../lib/sabnzbd';
  import type { General } from '../lib/settingsFields';
  import { toast } from '../lib/toast.svelte';
  import LoadError from './LoadError.svelte';
  import Modal from './Modal.svelte';

  // CLEAN-12: the rule, and what it would pick now, before it is saved.
  let { open = $bindable() }: { open: boolean } = $props();
  type Rule = Pick<General, 'cleanup_auto' | 'cleanup_auto_days' | 'cleanup_auto_notice' | 'cleanup_auto_low_only'>;
  let rule = $state<Rule | null>(null);
  let limit = $state(0);
  let found = $state.raw<{ titles: CleanupTitle[]; unknown: string[] } | null>(null);
  let error = $state('');
  let saving = $state(false);

  async function load() {
    error = '';
    try {
      const g = await get<General>('/api/settings/general');
      limit = g.disk_space_low_gb;
      rule = { cleanup_auto: g.cleanup_auto, cleanup_auto_days: g.cleanup_auto_days, cleanup_auto_notice: g.cleanup_auto_notice, cleanup_auto_low_only: g.cleanup_auto_low_only };
    } catch (e) {
      error = message(e);
    }
  }
  $effect(() => { if (open) load(); else rule = null; });

  const valid = (n: number, min: number, max: number) => Number.isInteger(n) && n >= min && n <= max;
  const query = $derived(rule && valid(rule.cleanup_auto_days, 7, 3650) ? `/api/cleanup/auto?days=${rule.cleanup_auto_days}&lowOnly=${rule.cleanup_auto_low_only}` : '');
  $effect(() => {
    const url = query;
    found = null;
    if (!url) return;
    const wait = setTimeout(() => get<typeof found>(url).then((f) => { if (url === query) [found, error] = [f, '']; }, (e) => { if (url === query) error = message(e); }), 400); // not at every digit
    return () => clearTimeout(wait);
  });

  async function save(e: SubmitEvent) {
    e.preventDefault();
    saving = true;
    error = '';
    try {
      await put('/api/settings/general', rule);
      toast(rule!.cleanup_auto ? 'Saved. Titles are given their day within half an hour.' : 'Saved. Nothing is deleted by the rule.', true);
      open = false;
    } catch (err) {
      error = err instanceof ApiError ? (Object.values(err.fields)[0]?.[0] ?? err.message) : message(err);
    } finally {
      saving = false;
    }
  }
  const size = $derived(bytes((found?.titles ?? []).reduce((n, t) => n + t.size, 0)));
</script>

<Modal bind:open title="Clean up by itself">
  {#if !rule}
    {#if error}<LoadError small text={error} retry={load} />{:else}<p class="muted small" role="status">Loading…</p>{/if}
  {:else}
    <form onsubmit={save}>
      <p>Puts movies and shows under Leaving soon by itself, and deletes them with their files on their day, unless somebody presses Keep, plays them or puts them on a list first.</p>
      <label class="check"><input type="checkbox" bind:checked={rule.cleanup_auto} /> <span>Turn on</span></label>
      <label>Everyone who started it finished it, at least so many days ago
        <input type="number" inputmode="numeric" min="7" max="3650" step="1" required bind:value={rule.cleanup_auto_days} /></label>
      <label>Days under Leaving soon before it is deleted
        <input type="number" inputmode="numeric" min="3" max="90" step="1" required bind:value={rule.cleanup_auto_notice} /></label>
      <label class="check"><input type="checkbox" bind:checked={rule.cleanup_auto_low_only} /> <span>Only on disks that are low on space, and only as much as makes room</span></label>
      {#if rule.cleanup_auto_low_only}
        <p class="muted small">{#if limit}A disk is low with less than {limit} GB free (<a href="/settings#disk_space_low_gb">Low disk space</a>). What was finished longest ago goes first.{:else}<a href="/settings#disk_space_low_gb">Low disk space</a> is 0, so no disk counts as low and nothing is picked.{/if}</p>
      {:else}
        <p class="warning small">Everything that matches is deleted, also while there is plenty of room.</p>
      {/if}
      <p class="muted small">Favourites, titles on a list, those you keep and shows that still get new episodes are left out.</p>
      <div aria-live="polite">
        {#if found}
          <p><strong>{found.titles.length ? `Now it would pick ${formatCount(found.titles.length)} title${found.titles.length === 1 ? '' : 's'} (${size}):` : 'Now it would pick nothing.'}</strong></p>
          {#if found.unknown.length}<p class="warning small">Without {found.unknown.join(', ')}: {found.unknown.length === 1 ? "it didn't answer, or its" : "they didn't answer, or their"} free space isn't known yet.</p>{/if}
          {#if found.titles.length}
            <ul class="names small">{#each found.titles as t (keyOf(t))}<li>{t.title}{t.year ? ` (${t.year})` : ''} <span class="muted">{bytes(t.size)}, last played {date(t.since)}</span></li>{/each}</ul>
          {/if}
        {:else if query && !error}<p class="muted small">Looking what it would pick…</p>{/if}
      </div>
      {#if error}<p class="error small" role="alert">{error}</p>{/if}
      <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button> <button class={rule.cleanup_auto ? 'danger' : 'primary'} disabled={saving || !query}>{rule.cleanup_auto ? 'Save and delete by itself' : 'Save'}</button></div>
    </form>
  {/if}
</Modal>

<style>
  .names { margin: 0; padding-left: 1.2rem; max-height: 12rem; overflow-y: auto; overflow-wrap: anywhere; }
</style>
