// UI-81: a picture that can't load leaves its empty place, not the browser's broken-image icon. Error events don't bubble, so they are
// caught on the way down; an <img> that shows something else instead has its own onerror, which still runs.
export const nothing = 'data:image/svg+xml,%3Csvg xmlns="http://www.w3.org/2000/svg"/%3E';
export function hideBroken(doc: Document) {
  doc.addEventListener('error', (e) => {
    const img = e.target as HTMLImageElement | null;
    if (img?.tagName === 'IMG' && img.getAttribute('src') !== nothing) img.src = nothing;
  }, true);
}
