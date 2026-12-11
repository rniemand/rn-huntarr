// LIB-10: whether the library galleries show unmonitored items; one setting for every gallery, kept in this browser.
const key = 'rn-huntarr.library.unmonitored';

export const libraryPrefs = $state({ showUnmonitored: localStorage.getItem(key) !== 'hide' });

$effect.root(() => {
  $effect(() => {
    localStorage.setItem(key, libraryPrefs.showUnmonitored ? 'show' : 'hide');
  });
});

/** The items a gallery shows under the current setting. */
export const visible = <T extends { monitored: boolean }>(items: T[]) => (libraryPrefs.showUnmonitored ? items : items.filter((i) => i.monitored));
