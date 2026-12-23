// LIB-71: titles and artists are listed without a leading The, A or An, as Sonarr, Radarr and Lidarr do. The server's TitleSort does the same.
export const sortName = (title: string) => title.replace(/^(?:the|an?)\s+(?=\S)/i, '');

const compare = new Intl.Collator(undefined, { numeric: true }).compare;
export const byTitle = (a: string, b: string) => compare(sortName(a), sortName(b));
