import { pickRows } from './pick';

/** LIB-68: a library's selection: whether a click ticks an item instead of opening it, and the ids ticked. */
export class Picker {
  on = $state(false);
  ids = $state.raw(new Set<number>());
  private last: number | null = null;

  toggle() {
    this.on = !this.on;
    this.clear();
  }
  clear() {
    [this.ids, this.last] = [new Set(), null];
  }
  /** `order`: the ids shown, for a shift-click's range. */
  pick(order: number[], id: number, shift: boolean) {
    [this.ids, this.last] = [pickRows(this.ids, order, id, this.last, shift), id];
  }
}
