import Tooltip from 'bootstrap/js/dist/tooltip';

/** `use:tip={text}`: a Bootstrap tooltip (plain text, never HTML) on hover and keyboard focus; none on touch screens. */
export function tip(node: HTMLElement, title: string) {
  // MOB-05: no hover on touch screens, where a tap only popped the tip up after the action (and left it there).
  if (matchMedia('(hover: none) and (pointer: coarse)').matches) return {};
  // Inside a modal <dialog> (the top layer) a tooltip on <body> would be drawn under it, so it goes in the dialog.
  const t = new Tooltip(node, { title, trigger: 'hover focus', placement: 'top', container: node.closest('dialog') ?? 'body' });
  // A click leaves the button focused, and the focus trigger then kept the tip open after the pointer left; a click can
  // also move the button (collapsing a card), leaving the tip where it was. hide() clears both triggers.
  const hide = () => t.hide();
  node.addEventListener('click', hide);
  return {
    update: (next: string) => t.setContent({ '.tooltip-inner': next }),
    destroy: () => {
      node.removeEventListener('click', hide);
      t.dispose();
      // a tip that is still fading calls these when it is done, and dispose() took them away (a known Bootstrap error)
      Object.assign(t, { _activeTrigger: {}, _element: document.createElement('span') });
    },
  };
}
