<script module lang="ts">
  export interface HomeTab<T> {
    id: T; label: string; icon: string;
    tone?: 'good' | 'warn' | 'bad' | 'muted' | null; status?: string; // the dot, and what it means
    wanted?: number | null; upgrades?: number | null;
    dim?: boolean; // not configured
    href?: string | null; // HOME-04: the app's own web page, opened in a new tab from the tile's corner
  }
</script>

<script lang="ts" generics="T extends string">
  import { tip } from '../lib/tooltip';
  import { open } from '../lib/icons';
  // HOME-03: Home's app tabs, as tiles (WAI-ARIA tabs: arrow keys move between them). Each shows the app's icon and name, a
  // status dot, and the wanted (missing) and upgrade counts while above zero. Panels use id `home-panel-{id}`.
  let { tabs, active = $bindable() }: { tabs: HomeTab<T>[]; active: T } = $props();

  // what the tile says, read out as its name
  const spoken = (t: HomeTab<T>) => [t.label, t.status, t.wanted ? `${t.wanted} wanted` : '', t.upgrades ? `${t.upgrades} upgrades` : ''].filter(Boolean).join(', ');

  function key(e: KeyboardEvent) {
    const step = e.key === 'ArrowRight' || e.key === 'ArrowDown' ? 1 : e.key === 'ArrowLeft' || e.key === 'ArrowUp' ? -1 : 0;
    if (!step) return;
    e.preventDefault();
    const i = tabs.findIndex((t) => t.id === active);
    active = tabs[(i + step + tabs.length) % tabs.length].id;
    document.getElementById(`home-tab-${active}`)?.focus();
  }
</script>

<div class="home-tabs" role="tablist" aria-label="Apps">
  {#each tabs as t (t.id)}
    <div class="tile" role="presentation">
    <button type="button" role="tab" id={`home-tab-${t.id}`} aria-controls={`home-panel-${t.id}`} aria-selected={active === t.id}
      tabindex={active === t.id ? 0 : -1} aria-label={spoken(t)} class:dim={t.dim} class:linked={!!t.href} onclick={() => (active = t.id)} onkeydown={key}>
      <span class="glyph">
        <span class="icon" aria-hidden="true" style:mask-image={`url("${t.icon}")`}></span>
        {#if t.tone}<span class="dot {t.tone}" title={t.status}></span>{/if}
      </span>
      <span class="name">{t.label}</span>
      {#if t.wanted || t.upgrades}
        <span class="pills">
          {#if t.wanted}<span class="pill wanted" title={`${t.wanted.toLocaleString()} wanted (missing)`}>{t.wanted.toLocaleString()}</span>{/if}
          {#if t.upgrades}<span class="pill upgrades" title={`${t.upgrades.toLocaleString()} to upgrade`}>↑{t.upgrades.toLocaleString()}</span>{/if}
        </span>
      {/if}
    </button>
    {#if t.href}
      <!-- outside the tab button: a link can't sit inside a button -->
      <a class="open" href={t.href} target="_blank" rel="noopener noreferrer" aria-label={`Open ${t.label} in a new tab`} use:tip={`Open ${t.label}`}>
        <span class="icon" aria-hidden="true" style:mask-image={`url("${open}")`}></span>
      </a>
    {/if}
    </div>
  {/each}
</div>

<style>
  .home-tabs { display: grid; grid-template-columns: repeat(auto-fill, minmax(12rem, 1fr)); gap: 0.5rem; margin-bottom: 1rem; }
  [role='tab'] {
    display: flex; align-items: center; justify-content: flex-start; gap: 0.5rem; min-height: 3.25rem; padding: 0.5rem 0.75rem; text-align: left;
    background: var(--panel); border: 1px solid var(--border); border-radius: var(--radius); color: var(--muted);
    transition: color var(--ease), border-color var(--ease), background var(--ease);
  }
  @media not ((hover: none) and (pointer: coarse)) { [role='tab']:hover { color: var(--text); border-color: var(--border-strong); background: var(--hover); } }
  [role='tab'][aria-selected='true'] {
    color: var(--text); border-color: color-mix(in srgb, var(--accent) 60%, transparent);
    background: color-mix(in srgb, var(--accent) 14%, var(--panel)); box-shadow: inset 0 -2px 0 var(--accent);
  }
  .dim { opacity: 0.55; }
  .tile { position: relative; display: grid; grid-template-columns: minmax(0, 1fr); } /* minmax: the tile may shrink below its contents, so it never spills into the next one */
  .linked { padding-right: 1.9rem; }
  .open { position: absolute; top: 50%; right: 0.4rem; transform: translateY(-50%); display: grid; place-items: center; width: 1.6rem; height: 1.6rem;
    border-radius: var(--radius-sm); color: var(--muted); transition: color var(--ease), background var(--ease); }
  .open .icon { width: 0.95rem; height: 0.95rem; }
  .open:focus-visible { color: var(--text); }
  @media not ((hover: none) and (pointer: coarse)) { .open:hover { color: var(--accent); background: var(--hover); } }
  .icon { flex: none; width: 1.25rem; height: 1.25rem; background: currentColor; mask: no-repeat center / contain; }
  [aria-selected='true'] .icon { background: var(--accent); }
  .name { font-weight: 600; min-width: 2.5rem; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  /* the status dot sits on the icon's corner, so one line holds the name and both counts */
  .glyph { position: relative; flex: none; display: grid; }
  .dot { position: absolute; right: -0.2rem; bottom: -0.15rem; width: 0.5rem; height: 0.5rem; border-radius: 50%; background: var(--muted); box-shadow: 0 0 0 2px var(--panel); }
  .dot.good { background: var(--good); }
  .dot.warn { background: var(--warning); }
  .dot.bad { background: var(--error); }
  .pills { flex: none; margin-left: auto; display: flex; gap: 0.2rem; }
  .pill { padding: 0 0.3rem; border-radius: 999px; font-size: 0.72rem; line-height: 1.25rem; font-weight: 600; font-variant-numeric: tabular-nums; }
  .pill.wanted { background: color-mix(in srgb, var(--warning) 22%, transparent); color: var(--warning); }
  .pill.upgrades { background: color-mix(in srgb, var(--upgrade) 22%, transparent); color: var(--upgrade); }
  @media (max-width: 480px) { .home-tabs { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
</style>
