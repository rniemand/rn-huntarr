<script lang="ts">
  import { onDestroy } from 'svelte';
  import { toasts, dismiss, hold, release } from '../lib/toast.svelte';
  onDestroy(release); // a dialog closed under the pointer
</script>

<!-- UI-22: the app-wide messages, bottom right (above the phone mini player).
     UI-47: an open dialog shows its own copy, as the page behind it can't be clicked. -->
<div class="toasts" role="presentation" aria-live="polite" onpointerenter={hold} onpointerleave={release} onfocusin={hold} onfocusout={release}>
  {#each toasts as t (t.id)}
    <div class="toast" class:bad={!t.ok} role={t.ok ? 'status' : 'alert'}>
      <span>{t.text}</span>
      {#if t.action}<button type="button" class="act" onclick={() => { dismiss(t.id); t.action!.run(); }}>{t.action.label}</button>{/if}
      <button type="button" class="dismiss" aria-label="Dismiss" onclick={() => dismiss(t.id)}>×</button>
    </div>
  {/each}
</div>

<style>
  .toasts { position: fixed; z-index: 20; right: calc(1rem + env(safe-area-inset-right)); bottom: calc(1rem + env(safe-area-inset-bottom));
    display: grid; gap: 0.5rem; justify-items: end; width: min(24rem, calc(100vw - 2rem)); pointer-events: none; }
  .toast { pointer-events: auto; display: flex; align-items: center; gap: 0.5rem; padding: 0.55rem 0.5rem 0.55rem 0.85rem;
    border: 1px solid var(--border); border-left: 3px solid var(--accent); border-radius: var(--radius-sm);
    background: var(--panel); color: var(--text); box-shadow: 0 8px 24px rgb(0 0 0 / 0.3); font-size: 0.875rem; animation: in 0.18s ease-out; }
  .toast.bad { border-left-color: var(--error); }
  .toast span { flex: 1; min-width: 0; overflow-wrap: anywhere; }
  .act { flex: none; min-height: 0; padding: 0.2rem 0.6rem; font-size: 0.8rem; font-weight: 600; color: var(--accent); }
  .dismiss { flex: none; min-height: 0; padding: 0 0.35rem; border: none; background: none; color: var(--muted); font-size: 1.1rem; line-height: 1; }
  .dismiss:hover { color: var(--text); background: none; }
  @keyframes in { from { transform: translateY(0.5rem); opacity: 0; } }
  @media (prefers-reduced-motion: reduce) { .toast { animation: none; } }
  /* Phones: above the docked mini player (PLAY-14). */
  @media (max-width: 600px) { .toasts { bottom: calc(5.5rem + env(safe-area-inset-bottom)); } }
</style>
