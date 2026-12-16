// LIB-10: whether the library galleries show unmonitored items; one setting for every gallery, kept in this browser.
const key = 'rn-huntarr.library.unmonitored';

// LIB-32: the Radarr library as posters or a table.
const viewKey = 'rn-huntarr.library.radarr-view';

export const libraryPrefs = $state({
  showUnmonitored: localStorage.getItem(key) !== 'hide',
  radarrTable: localStorage.getItem(viewKey) === 'table',
});

$effect.root(() => {
  $effect(() => {
    localStorage.setItem(key, libraryPrefs.showUnmonitored ? 'show' : 'hide');
  });
  $effect(() => {
    localStorage.setItem(viewKey, libraryPrefs.radarrTable ? 'table' : 'posters');
  });
});

/** The items a gallery shows under the current setting. */
export const visible = <T extends { monitored: boolean }>(items: T[]) => (libraryPrefs.showUnmonitored ? items : items.filter((i) => i.monitored));
