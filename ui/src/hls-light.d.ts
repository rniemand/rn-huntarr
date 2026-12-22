// hls.js ships no types for its light build, which has the same API without what we don't use.
declare module 'hls.js/light' {
  export { default } from 'hls.js';
}
