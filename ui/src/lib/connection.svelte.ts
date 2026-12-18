// UI-38: whether RnHuntarr itself answers. A request that gets no answer at all (not an error from it) marks the
// connection lost; any answer marks it back. The banner in the layout checks every 5 seconds while it's lost.
export const connection = $state({ lost: false });
