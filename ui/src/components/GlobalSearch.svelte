<script lang="ts">
  import { get, getSearch, message } from '../lib/api';
  import { navigate, openView } from '../lib/router.svelte';
  import { tv, film, music, open as openIcon, play, home, history, logs, scheduling, settings, playlist, jobs, cleanup, calendar, media, user, users, search as searchIcon, queue as queueIcon } from '../lib/icons';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';
  import { findSettings } from '../lib/settingsFields';
  import { playlists, loadPlaylists, songCount } from '../lib/playlists.svelte';
  import { lists, loadLists } from '../lib/lists.svelte';
  import { sources } from '../lib/titles.svelte';
  import { lookupPath } from '../lib/url';
  import { enqueue, entry, playNow } from '../lib/player.svelte';
  import { session } from '../lib/session.svelte';
  import IconButton from './IconButton.svelte';
  import LoadError from './LoadError.svelte';
  import Toasts from './Toasts.svelte';
  import { toast } from '../lib/toast.svelte';

  // LIB-26: Ctrl+Space (or a search button in the layout, MOB-04) opens a search over every Sonarr, Radarr and Lidarr library. Enter or a click opens the hit in
  // RnHuntarr; each hit's icon opens it in the *arr in a new tab. Escape, Cancel or a click on the backdrop closes it.
  interface Hit { app: 'sonarr' | 'radarr' | 'lidarr'; instance_name: string; kind: string; title: string; subtitle: string | null; path: string; link: string | null; image: string | null; instance_id: string; watch_id?: number | null;
    song: { track_id: number; artist_id: number; album_id: number; artist: string; album: string; has_file: boolean; track_file_id: number } | null }
  // UI-52: besides the libraries: RnHuntarr's pages, settings and playlists and, when no library has it, finding it in each app (FIND-01).
  type Row = Pick<Hit, 'title' | 'path'> & Partial<Hit> & { icon: string; about: string };
  const icons = { sonarr: tv, radarr: film, lidarr: music };

  // LIB-44: which libraries to search, and whether episodes and tracks (the slow part) are included; both kept in this browser.
  const scopes = [
    { id: '', label: 'All', placeholder: 'Search your libraries, lists, pages and settings…', deep: 'episodes and tracks' },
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

  const pages: [string, string, string, string][] = [ // path, name, icon, other words for it
    ['/', 'Home', home, 'dashboard queue'],
    ['/media', 'My Media', media, 'watch play continue watching'], ['/media/movies', 'Movies', film, 'my media watch films'], ['/media/shows', 'Shows', tv, 'my media watch series tv'], // UI-73
    ['/media/pick', 'Pick together', media, 'my media choose decide vote what to watch others'], ['/media/messages', 'Messages', media, 'my media notifications bell inbox news recommended'],
    ['/media/downloads', 'Downloads', media, 'my media videos phone offline saved smaller'], ['/media/year', 'Your year', history, 'my media look back statistics review'], ['/saved', 'On this device', playlist, 'my songs music offline saved downloaded'],
    ['/media/nights', 'Movie nights', film, 'my media plan invite watch together evening'],
    ['/media/music', 'Music', music, 'my media artists listen'], ['/media/albums', 'Albums', music, 'my media music records listen'], ['/media/collections', 'Collections', film, 'my media watch film series movies trilogy'], ['/media/list', 'My List', media, 'my media watch later watchlist'], ['/media/history', 'Watch history', history, 'my media watched seen'], ['/media/viewing', 'Your viewing', history, 'my media statistics hours watched year'], ['/media/listening', 'Your listening', music, 'my media music statistics hours played year songs artists'], ['/media/requests', 'Requests', media, 'my media ask approve decline add'], ['/media/problems', 'Problems', media, 'my media report reported wrong broken solved'], ['/media/moments', 'Your moments', history, 'my media saved scenes notes bookmarks'], ['/media/listen', 'Listen together', music, 'my media music others in step'], ['/media/thumbs', 'Your thumbs', media, 'my media liked disliked rating up down'],
    ...(session.mode === 'login' ? [['/user', 'Account', user, 'password two-factor sign-in profile'], ['/users', 'Users', users, 'accounts people roles']] as [string, string, string, string][] : []),
    ['/media/wake-up', 'Wake up to music', music, 'alarm clock morning speaker playlist timer'],
    ['/liked', 'Liked songs', playlist, 'my songs music favourites'], ['/rated', 'Top rated songs', playlist, 'my songs music stars'],
    ['/recent', 'Recently played', playlist, 'my songs music'], ['/disliked', 'Disliked songs', playlist, 'my songs music'],
    ['/skipped-artists', 'Skipped artists', playlist, 'my songs music shuffle'], ['/skipped-albums', 'Skipped albums', playlist, 'my songs music shuffle'], ['/jobs', 'Jobs', jobs, 'encoder encoding compress queue subtitles background tasks'],
    ['/calendar', 'Calendar', calendar, 'releases upcoming airing schedule'], ['/media/following', 'Following', tv, 'my media shows artists you follow messages notifications new episodes albums'], ['/cleanup', 'Clean up', cleanup, 'disk space delete watched suggestions'],
    ['/?app=history', 'History', history, 'searches'], ['/logs', 'Logs', logs, 'errors'], ['/scheduling', 'Scheduling', scheduling, 'schedules pause hours'],
    ['/settings', 'Settings', settings, 'options preferences'], ['/performance', 'Performance', settings, 'cpu memory load'],
    ['/apps/sonarr', 'Sonarr settings', tv, 'instances app'], ['/apps/radarr', 'Radarr settings', film, 'instances app'], ['/apps/lidarr', 'Lidarr settings', music, 'instances app'],
    ['/apps/sabnzbd', 'SABnzbd settings', settings, 'instances app downloads'], ['/apps/prowlarr', 'Prowlarr settings', settings, 'app indexers'],
    ['/apps/profilarr', 'Profilarr settings', settings, 'app quality profiles'],
    ['/apps/plex', 'Plex settings', settings, 'app watch history sync'],
  ];
  const admin = session.role === 'admin'; // USERS-22: users find what they can play, their playlists and their own pages
  const mine = (path: string) => admin || path === '/' || /^\/(liked|rated|recent|saved|disliked|skipped|media|calendar$|user$)/.test(path);
  let connected = $state<AppName[]>([]); // the *arrs to offer a lookup in
  let searched = $state(''); // the query `hits` answer
  let close = $state(false); // LIB-107: nothing has its words; `hits` are named almost like it

  let dialog: HTMLDialogElement;
  let input = $state<HTMLInputElement>();
  let query = $state('');
  let hits = $state<Hit[]>([]);
  let selected = $state(0);
  let loading = $state(false);
  let error = $state('');
  const own = $derived.by((): Row[] => {
    const q = query.trim().toLowerCase();
    if (scope || q.length < 2) return [];
    const words = q.split(/\s+/);
    const has = (text: string) => words.every((w) => text.toLowerCase().includes(w));
    return [
      ...pages.filter(([path, name, , more]) => mine(path) && has(`${name} ${more}`)).map(([path, title, icon]) => ({ title, path, icon, about: 'Page' })).slice(0, 4),
      ...(playlists.list ?? []).filter((p) => has(p.name)).map((p) => ({ title: p.name, path: `/queues/${p.id}`, icon: playlist, about: `Playlist · ${songCount(p.track_count)}` })).slice(0, 4),
      ...(lists.list ?? []).filter((l) => has(l.name)).map((l) => ({ title: l.name, path: `/media/list/${l.id}`, icon: media, about: `List${l.owner ? ` · ${l.owner}` : ''}` })).slice(0, 4),
      ...(admin ? findSettings(q) : []).map((f) => ({ title: f.label, path: `/settings#${f.key}`, icon: settings, about: `Setting · ${f.tab}` })).slice(0, 4),
    ];
  });
  // UI-69: the last things opened from here, offered before anything is typed; kept in this browser for each user.
  type Opened = Omit<Row, 'icon' | 'song'>;
  const openedKey = `rn-huntarr.search.opened.${session.username ?? ''}`;
  const readOpened = (): Opened[] => { try { const v = JSON.parse(localStorage.getItem(openedKey) ?? '[]'); return Array.isArray(v) ? v : []; } catch { return []; } };
  let opened = $state.raw(readOpened());
  function setOpened(list: Opened[]) {
    opened = list;
    localStorage.setItem(openedKey, JSON.stringify(list));
  }
  function remember({ title, path, about, app, kind, instance_id, instance_name, image, link }: Row) {
    setOpened([{ title, path, about, app, kind, instance_id, instance_name, image, link }, ...opened.filter((o) => o.path !== path)].slice(0, 8));
  }
  const recent = $derived(opened.filter((o) => (!scope || o.app === scope) && !(o.path.startsWith('/queues/') && playlists.list?.every((p) => `/queues/${p.id}` !== o.path))
    && !(o.path.startsWith('/media/list/') && lists.list?.every((l) => `/media/list/${l.id}` !== o.path))) // a deleted playlist or list
    .map((o): Row => ({ ...o, icon: o.app ? icons[o.app] : o.path.startsWith('/queues/') ? playlist : o.path.startsWith('/media/list/') ? media : pages.find(([path]) => path === o.path)?.[2] ?? settings })));
  const lookups = $derived.by((): Row[] => {
    if (!query.trim() || searched !== query.trim() || loading || error || (hits.length && !close)) return [];
    if (session.role === 'user') return sources.list?.some((s) => !scope || s.app === scope) ? [{ title: `Ask for “${searched}”`, icon: searchIcon, about: 'Not in the library? Ask to have it added',
      path: `/media/requests?term=${encodeURIComponent(searched.slice(0, 200))}${scope === 'lidarr' ? '&kind=artist' : ''}` }] : []; // REQ-12
    return connected.filter((a) => !scope || a === scope).map((a): Row => ({ title: `Look up “${searched}” in ${appTitles[a]}`, icon: searchIcon, about: 'Not in your library? Find it and add it',
      path: lookupPath(a, searched) }));
  });
  // A page, playlist or setting whose name starts with the query comes first; the rest go after the library.
  const starts = (r: Row) => r.title.toLowerCase().startsWith(query.trim().toLowerCase());
  const rows = $derived<Row[]>(!query.trim() ? recent : [...own.filter(starts), ...hits.map((h) => ({ ...h, icon: icons[h.app], about: `${h.kind}${h.subtitle ? ` · ${h.subtitle}` : ''} · ${h.instance_name}` })),
    ...own.filter((r) => !starts(r)), ...lookups]);
  let seq = 0;
  let timer: ReturnType<typeof setTimeout>;
  let broken = $state(new Set<string>()); // covers that failed to load: their hits fall back to the app icon

  /** MOB-04: also opened from the search buttons in the layout, for touch devices. */
  export function show() {
    loadPlaylists();
    loadLists().catch(() => {});
    if (admin) get<InstanceStatus[]>('/api/status').then((all) => (connected = (['sonarr', 'radarr', 'lidarr'] as const).filter((a) => all.some((i) => i.app === a)))).catch(() => {});
    dialog.showModal();
    input?.focus();
    input?.select(); // LIB-97: what was searched last is still there; typing replaces it
    search();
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
    selected = 0;
    if (!q) {
      hits = [];
      loading = false;
      return;
    }
    loading = true;
    timer = setTimeout(async () => {
      try {
        // LIB-70: what is there at once, then again (the server waits up to 5 s) until every library is in.
        for (let quick = '&quick=true', partial = true; partial; quick = '') {
          const found = await getSearch<Hit>(`/api/search?q=${encodeURIComponent(q)}${params}${quick}`);
          if (mine !== seq || !dialog.open) return; // a newer query is on its way, or nobody is looking
          const chosen = selected ? rows[selected] : undefined; // stays chosen when later hits move it
          [hits, searched, partial, close] = [found.hits, q, found.partial, found.close];
          if (chosen) selected = Math.max(0, rows.findIndex((r) => r.path === chosen.path && r.title === chosen.title && r.about === chosen.about));
          error = '';
        }
      } catch (e) {
        if (mine === seq) error = message(e);
      } finally {
        if (mine === seq) loading = false;
      }
    }, 100);
  }

  function go(row: Row | undefined) {
    if (!row) return;
    dialog.close();
    if (row.icon !== searchIcon) remember(row); // not a lookup
    if (row.kind) navigate(row.path);
    else openView(row.path);
  }
  function songOf(row: Row) {
    const s = row.song!;
    return entry({ instanceId: row.instance_id!, trackFileId: s.track_file_id, trackId: s.track_id, artistId: s.artist_id, albumId: s.album_id,
      title: row.title, artist: s.artist, album: s.album, albumUrl: row.path, cover: row.image ?? null });
  }
  function playSong(row: Row) {
    dialog.close();
    playNow([songOf(row)]);
  }
  // UI-78
  function watch(row: Row) {
    dialog.close();
    remember(row);
    navigate(`/watch/${row.app}/${row.instance_id}/${row.watch_id}`);
  }
  function queueSong(row: Row) {
    enqueue([songOf(row)]);
    toast(`Added ${row.title} to the queue.`);
  }

  function onInputKey(e: KeyboardEvent) {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      if (!rows.length) return;
      selected = (selected + (e.key === 'ArrowDown' ? 1 : rows.length - 1)) % rows.length;
      document.getElementById(`global-search-${selected}`)?.scrollIntoView({ block: 'nearest' });
    } else if (e.key === 'Enter') {
      e.preventDefault();
      const row = rows[selected];
      if (e.shiftKey && row?.song?.track_file_id) playSong(row);
      else if (e.shiftKey && row?.watch_id) watch(row);
      else go(row);
    }
  }
</script>

<svelte:window onkeydown={onkey} />

<!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_noninteractive_element_interactions -->
<dialog class="global-search" bind:this={dialog} aria-label="Search" onclick={(e) => e.target === dialog && dialog.close()}>
  <div class="box">
    <div class="field">
      <input bind:this={input} bind:value={query} oninput={search} onkeydown={onInputKey} type="search" placeholder={admin || scope ? current.placeholder : 'Search shows, movies, music and lists…'}
        aria-label="Search" aria-controls="global-search-results" aria-activedescendant={rows.length ? `global-search-${selected}` : undefined} autocomplete="off" />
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
      <div class="status"><LoadError text={error} retry={search} /></div>
    {:else if query.trim() && !loading && hits.length === 0 && (lookups.length || !rows.length)}
      <p class="muted status" role="status">Nothing in your libraries matches.</p>
    {:else if loading && hits.length === 0}
      <p class="muted status">Searching…</p>
    {/if}
    {#if query.trim() && close && hits.length}<p class="muted small status" role="status">Nothing in your libraries has “{searched}” in its name. Did you mean one of these?</p>{/if}
    {#if !query.trim() && recent.length}
      <p class="muted small status recent">Recently opened <button type="button" class="link" onclick={() => { setOpened([]); input?.focus(); }}>Clear</button></p>
    {/if}
    <ul id="global-search-results" role="listbox" aria-label="Results">
      {#each rows as hit, i (hit.path + hit.about + hit.title + i)}
        <li id="global-search-{i}" role="option" aria-selected={i === selected} class:selected={i === selected} onmousemove={() => (selected = i)}>
          <a class="hit" href={hit.path} onclick={(e) => { e.preventDefault(); go(hit); }} tabindex="-1">
            <!-- LIB-45: the poster or cover (an episode's show, a track's album); music is square -->
            <span class="thumb" class:square={!hit.app || hit.app === 'lidarr'} aria-hidden="true">
              {#if hit.image && !broken.has(hit.image)}
                <img src={hit.image} alt="" loading="lazy" decoding="async" onerror={() => (broken = new Set(broken).add(hit.image!))} />
              {:else}
                <span class="icon" style:mask-image={`url("${hit.icon}")`}></span>
              {/if}
            </span>
            <span class="text">
              <span class="title">{hit.title}</span>
              <span class="muted small">{hit.about}</span>
            </span>
          </a>
          {#if hit.song?.track_file_id}<IconButton icon={play} label={`Play ${hit.title}`} onclick={() => playSong(hit)} plain />
            <IconButton icon={queueIcon} label={`Add ${hit.title} to the queue`} onclick={() => queueSong(hit)} plain />{/if}
          {#if hit.watch_id}<IconButton icon={play} label={`Play ${hit.title}`} onclick={() => watch(hit)} plain />{/if}
          {#if hit.link}<IconButton icon={openIcon} label="Open in {hit.instance_name}" href={hit.link} plain />{/if}
        </li>
      {/each}
    </ul>
    <p class="muted small hint">↑ ↓ to choose · Enter to open · Shift+Enter to play · Esc to close</p>
  </div>
  <Toasts />
</dialog>

<style>
  .global-search { padding: 0; border: 1px solid var(--border); border-radius: var(--radius); background: var(--panel); color: var(--text);
    width: min(40rem, calc(100vw - 2rem)); box-shadow: 0 20px 50px rgb(0 0 0 / 0.5); }
  .global-search::backdrop { background: rgb(0 0 0 / 0.45); backdrop-filter: blur(6px); }
  .box { display: flex; flex-direction: column; }
  .field { display: flex; align-items: center; gap: 0.5rem; padding-right: 1rem; border-bottom: 1px solid var(--border); }
  .field input { flex: 1; min-width: 0; border: none; border-radius: 0; font-size: 1.1rem; padding: 0.9rem 1rem; background: transparent; width: 100%; }
  .field input:focus { outline: none; box-shadow: none; }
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
  .recent { display: flex; justify-content: space-between; padding-bottom: 0; }
  .status :global(p) { margin: 0; }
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
