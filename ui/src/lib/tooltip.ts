import Tooltip from 'bootstrap/js/dist/tooltip';

/** `use:tip={text}`: a Bootstrap tooltip (plain text, never HTML) on hover and keyboard focus. */
export function tip(node: HTMLElement, title: string) {
  // Inside a modal <dialog> (the top layer) a tooltip on <body> would be drawn under it, so it goes in the dialog.
  const t = new Tooltip(node, { title, trigger: 'hover focus', placement: 'top', container: node.closest('dialog') ?? 'body' });
  return {
    update: (next: string) => t.setContent({ '.tooltip-inner': next }),
    destroy: () => t.dispose(),
  };
}
