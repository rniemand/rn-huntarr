// REQ-28: a movie's or show's page on IMDb or TMDB, as shared from there. The server reads which one it is (TitleLink); here only: is there one, and where in what was shared.
const link = /\b(?:imdb\.com\/(?:[a-z]{2}(?:-[a-z]{2})?\/)?title\/tt\d{6,10}|(?:themoviedb|tmdb)\.org\/(?:movie|tv)\/\d+)/i;
export const isTitleLink = (text: string) => link.test(text);
/** What the share sheet gave (?url, ?text, ?title): the link wherever it is in it, else the words without any other link. */
export function sharedTerm(params: URLSearchParams): string {
  const parts = ['url', 'text', 'title'].map((k) => params.get(k)?.trim() ?? '');
  const found = parts.map((p) => link.exec(p)?.[0]).find(Boolean);
  return found ? `https://www.${found}` : (parts.reverse().map((p) => p.replace(/https?:\/\/\S+/gi, '').trim()).find(Boolean) ?? '').slice(0, 200);
}
