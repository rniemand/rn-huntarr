// UI-03: which forms have unsaved changes, so navigation and closing the tab can warn.

const forms = $state<Record<string, boolean>>({});

export function setDirty(id: string, dirty: boolean) {
  if (dirty) forms[id] = true;
  else delete forms[id];
}

export function anyDirty(): boolean {
  return Object.keys(forms).length > 0;
}

export function clearAll() {
  for (const id of Object.keys(forms)) delete forms[id];
}

window.addEventListener('beforeunload', (event) => {
  if (anyDirty()) event.preventDefault();
});
