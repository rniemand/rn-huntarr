import Tooltip from 'bootstrap/js/dist/tooltip';

/** `use:tip={text}`: a Bootstrap tooltip (plain text, never HTML) on hover and keyboard focus. */
export function tip(node: HTMLElement, title: string) {
  const t = new Tooltip(node, { title, trigger: 'hover focus', placement: 'top' });
  return {
    update: (next: string) => t.setContent({ '.tooltip-inner': next }),
    destroy: () => t.dispose(),
  };
}
