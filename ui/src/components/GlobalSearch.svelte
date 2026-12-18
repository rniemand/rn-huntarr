<script lang="ts">
  import { get, message } from '../lib/api';
  import { navigate } from '../lib/router.svelte';
  import { tv, film, music, open as openIcon } from '../lib/icons';
  import IconButton from './IconButton.svelte';

  // LIB-26: Ctrl+Space (or a search button in the layout, MOB-04) opens a search over every Sonarr, Radarr and Lidarr library. Enter or a click opens the hit in
  // RnHuntarr; each hit's icon opens it in the *arr in a new tab. Escape, Cancel or a click on the backdrop closes it.
  interface Hit { app: 'sonarr' | 'radarr' | 'lidarr'; instance_name: string; kind: string; title: string; subtitle: string | null; path: string; link: string | null; image: string | null }
  const icons = { sonarr: tv, radarr: film, lidarr: music };

  // LIB-44: which libraries to search, and whether episodes and tracks (the slow part) are included; both kept in this browser.
  const scopes = [
    { id: '', label: 'All', placeholder: 'Search shows, episodes, movies, artists, albums, tracks…', deep: 'episodes and tracks' },
    { id: 'sonarr', label: 'TV', placeholder: 'Search shows and episodes…', deep: 'episodes' },
    { id: 'radarr', label: 'Movies', placeholder: 'Search movies…', deep: '' },
    { id: 'lidarr', label: 'Music', placeholder: 'Search artists, albums, tracks…', deep: 'tracks' },
  ] as const;
  type Scope = (typeof scopes)[number]['id'];
  const scopeKey = 'rn-huntarr.search.library';
  const deepKey = 'rn-huntarr.search.deep';
  let scope = $state<Scope>(scopes.some((s) => s.id === localStorage.getItem(scopeKey)) ? (localStorage.getItem(scopeKey) as Scope) : '');
  let deep = $state(localStorage.getItem(deepKey) !== 'false');
  const current = $derived(scopes.find((s) => s.id === scope)!);
  const params = $derived(`${scope ? `&library=${scope}` : ''}${deep ? '' : '&deep=false'}`);

  function setScope(id: Scope) {
    scope = id;
    localStorage.setItem(scopeKey, id);
    changed();
  }

  function setDeep(on: boolean) {
    deep = on;
    localStorage.setItem(deepKey, String(on));
    changed();
  }

  function changed() {
    get(`/api/search?q=${params}`).catch(() => {}); // warms the newly chosen libraries
    search();
    input?.focus();
  }

  let dialog: HTMLDialogElement;
  let input = $state<HTMLInputElement>();
  let query = $state('');
  let hits = $state<Hit[]>([]);
  let selected = $state(0);
  let loading = $state(false);
  let error = $state('');
  let seq = 0;
  let timer: ReturnType<typeof setTimeout>;
  let broken = $state(new Set<string>()); // covers that failed to load: their hits fall back to the app icon

  /** MOB-04: also opened from the search buttons in the layout, for touch devices. */
  export function show() {
    query = '';
    hits = [];
    error = '';
    dialog.showModal();
    input?.focus();
    get(`/api/search?q=${params}`).catch(() => {}); // builds the indexes while the user types
  }

  function onkey(e: KeyboardEvent) {
    if (e.ctrlKey && e.code === 'Space') {
      e.preventDefault();
      if (dialog.open) dialog.close();
      else show();
    } else if (e.key === '/' && !e.ctrlKey && !e.metaKey && !e.altKey && !dialog.open && e.target instanceof Element
      && !(e.target instanceof HTMLElement && e.target.isContentEditable) && !e.target.closest('input, textarea, select, dialog')) {
      e.preventDefault(); // UI-29: '/' opens search too, except while typing
      show();
    }
  }

  function search() {
    clearTimeout(timer);
    const q = query.trim();
    const mine = ++seq;
    if (!q) {
      hits = [];
      loading = false;
      return;
    }
    loading = true;
    timer = setTimeout(async () => {
      try {
        const found = await get<Hit[]>(`/api/search?q=${encodeURIComponent(q)}${params}`);
        if (mine !== seq) return; // a newer query is on its way
        hits = found;
        selected = 0;
        error = '';
      } catch (e) {
        if (mine === seq) error = message(e);
      } finally {
        if (mine === seq) loading = false;
      }
    }, 200);
  }

  function go(hit: Hit | undefined) {
    if (!hit) return;
    dialog.close();
    navigate(hit.path);
  }

  function onInputKey(e: KeyboardEvent) {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      if (hits.length) selected = (selected + (e.key === 'ArrowDown' ? 1 : hits.length - 1)) % hits.length;
    } else if (e.key === 'Enter') {
      e.preventDefault();
      go(hits[selected]);
    }
  }
</script>

<svelte:window onkeydown={onkey} />

<!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_noninteractive_element_interactions -->
<dialog class="global-search" bind:this={dialog} aria-label="Search libraries" onclick={(e) => e.target === dialog && dialog.close()}>
  <div class="box">
    <div class="field">
      <input bind:this={input} bind:value={query} oninput={search} onkeydown={onInputKey} type="search" placeholder={current.placeholder}
        aria-label="Search" aria-controls="global-search-results" aria-activedescendant={hits.length ? `global-search-${selected}` : undefined} autocomplete="off" />
      <button type="button" class="link cancel" onclick={() => dialog.close()}>Cancel</button>
    </div>
    <div class="options">
      <div class="scopes" role="radiogroup" aria-label="Libraries">
        {#each scopes as s (s.id)}
          <label class:on={scope === s.id}>
            <input type="radio" name="global-search-scope" value={s.id} checked={scope === s.id} onchange={() => setScope(s.id)} />
            {#if s.id}<span class="icon" aria-hidden="true" style:mask-image={`url("${icons[s.id]}")`}></span>{/if}
            {s.label}
          </label>
        {/each}
      </div>
      {#if current.deep}
        <label class="check deep" title="Off: titles only, which is quicker">
          <input type="checkbox" checked={deep} onchange={(e) => setDeep(e.currentTarget.checked)} />
          Include {current.deep}
        </label>
      {/if}
    </div>
    {#if error}
      <p class="error status">{error}</p>
    {:else if query.trim() && !loading && hits.length === 0}
      <p class="muted status">No matches.</p>
    {:else if loading && hits.length === 0}
      <p class="muted status">Searching…</p>
    {/if}
    <ul id="global-search-results" role="listbox" aria-label="Results">
      {#each hits as hit, i (hit.path + hit.kind + hit.title + i)}
        <li id="global-search-{i}" role="option" aria-selected={i === selected} class:selected={i === selected} onmousemove={() => (selected = i)}>
          <a class="hit" href={hit.path} onclick={(e) => { e.preventDefault(); go(hit); }} tabindex="-1">
            <!-- LIB-45: the poster or cover (an episode's show, a track's album); music is square -->
            <span class="thumb" class:square={hit.app === 'lidarr'} aria-hidden="true">
              {#if hit.image && !broken.has(hit.image)}
                <img src={hit.image} alt="" loading="lazy" decoding="async" onerror={() => (broken = new Set(broken).add(hit.image!))} />
              {:else}
                <span class="icon" style:mask-image={`url("${icons[hit.app]}")`}></span>
              {/if}
            </span>
            <span class="text">
              <span class="title">{hit.title}</span>
              <span class="muted small">{hit.kind}{hit.subtitle ? ` · ${hit.subtitle}` : ''} · {hit.instance_name}</span>
            </span>
          </a>
          {#if hit.link}<IconButton icon={openIcon} label="Open in {hit.instance_name}" href={hit.link} plain />{/if}
        </li>
      {/each}
    </ul>
    <p class="muted small hint">↑ ↓ to choose · Enter to open · Esc to close</p>
  </div>
</dialog>

<style>
  .global-search { padding: 0; border: 1px solid var(--border); border-radius: var(--radius); background: var(--panel); color: var(--text);
    width: min(40rem, calc(100vw - 2rem)); box-shadow: 0 20px 50px rgb(0 0 0 / 0.5); }
  .global-search::backdrop { background: rgb(0 0 0 / 0.45); backdrop-filter: blur(6px); }
  .box { display: flex; flex-direction: column; }
  .field { display: flex; align-items: center; gap: 0.5rem; padding-right: 1rem; border-bottom: 1px solid var(--border); }
  input { flex: 1; min-width: 0; border: none; border-radius: 0; font-size: 1.1rem; padding: 0.9rem 1rem; background: transparent; width: 100%; }
  input:focus { outline: none; box-shadow: none; }
  .options { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; padding: 0.5rem 1rem; border-bottom: 1px solid var(--border); }
  .scopes { display: flex; gap: 0.25rem; }
  .scopes label { display: inline-flex; flex-direction: row; align-items: center; color: var(--text); gap: 0.35rem; padding: 0.25rem 0.7rem; border: 1px solid var(--border);
    border-radius: 999px; font-size: 0.85rem; cursor: pointer; user-select: none; }
  .scopes label:hover { background: var(--hover); }
  .scopes label.on { background: var(--accent); border-color: var(--accent); color: var(--accent-text); }
  .scopes label:has(input:focus-visible) { outline: 2px solid var(--accent); outline-offset: 2px; }
  .scopes input { position: absolute; opacity: 0; width: 1px; height: 1px; pointer-events: none; }
  .scopes .icon { width: 0.9rem; height: 0.9rem; }
  .deep { margin-left: auto; font-size: 0.85rem; color: var(--muted); }
  .status { margin: 0; padding: 0.75rem 1rem; }
  ul { list-style: none; margin: 0; padding: 0.25rem 0; max-height: 60dvh; overflow-y: auto; }
  ul:empty { display: none; }
  li { display: flex; align-items: center; gap: 0.5rem; padding-right: 0.5rem; }
  li.selected { background: var(--hover); }
  .hit { flex: 1; min-width: 0; display: flex; align-items: center; gap: 0.75rem; padding: 0.5rem 1rem; color: inherit; text-decoration: none; }
  .thumb { flex: none; display: grid; place-items: center; width: 2.25rem; height: 3.375rem; border-radius: var(--radius-sm);
    overflow: hidden; background: var(--panel-2); color: var(--muted); }
  .thumb.square { height: 2.25rem; }
  .thumb img { width: 100%; height: 100%; object-fit: cover; }
  .text { display: flex; flex-direction: column; min-width: 0; }
  .text > span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .hint { margin: 0; padding: 0.5rem 1rem; border-top: 1px solid var(--border); }
  /* MOB-13: on a phone the dialog sits at the top, so it doesn't jump as results arrive and the keyboard covers less */
  @media (max-width: 600px) {
    .global-search { margin: calc(0.5rem + env(safe-area-inset-top)) auto auto; width: calc(100vw - 1rem); }
    ul { max-height: 70dvh; }
  }
  @media (hover: none) and (pointer: coarse) { .hint { display: none; } } /* keyboard hints mean nothing on touch */
</style>
