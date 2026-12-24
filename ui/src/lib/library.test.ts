import { describe, expect, test } from 'vitest';
import { almost, typos, findTitles, matches, neighbours, sortAlbums, type AlbumOrder } from './library';

describe('findTitles (LIB-64)', () => {
  const all = ['The Office', 'S.W.A.T.', "Grey's Anatomy", 'Pokémon', 'Office Ladies', 'Aqua Teen Hunger Force', 'Mr. & Mrs. Smith'].map((title) => ({ title }));
  const find = (q: string) => findTitles(all, q).map((t) => t.title);

  test('nothing typed lists everything in the order given', () => expect(find('  ')).toEqual(all.map((t) => t.title)));
  test('every word counts, in any order', () => {
    expect(find('force aqua')).toEqual(['Aqua Teen Hunger Force']);
    expect(find('aqua office')).toEqual([]);
  });
  test('titles that start with it come first', () => expect(find('office')).toEqual(['Office Ladies', 'The Office']));
  test('accents and punctuation do not matter', () => {
    expect(find('pokemon')).toEqual(['Pokémon']);
    expect(find('swat')).toEqual(['S.W.A.T.']);
    expect(find('greys')).toEqual(["Grey's Anatomy"]);
    expect(find("grey's")).toEqual(["Grey's Anatomy"]);
    expect(find('mr mrs')).toEqual(['Mr. & Mrs. Smith']);
  });
  test('matches takes a title the same way (LIB-105)', () => {
    for (const q of ['spiderman', 'spider man', 'home spider', '']) expect(matches('Spider-Man: Far from Home', q)).toBe(true);
    for (const q of ['walle', 'wall-e', 'wall e']) expect(matches('WALL·E', q)).toBe(true);
    expect(matches('Ocean’s Eleven', "ocean's eleven")).toBe(true);
    expect(matches('The Ark', 'hear')).toBe(false); // not from inside a word into the next
    expect([matches('!!!', '!!!'), matches('Dune', '!!!')]).toEqual([true, false]);
  });
});

describe('neighbours (LIB-83)', () => {
  const of = (id: string) => neighbours([{ id: 7 }, { id: 3 }, { id: 9 }], id, 'show', (x) => `Show ${x.id}`, (x) => `/s/${x.id}`);
  test('the items either side', () => expect(of('3')).toEqual({ prev: { href: '/s/7', label: 'Previous show: Show 7' }, next: { href: '/s/9', label: 'Next show: Show 9' } }));
  test('nothing past an end', () => {
    expect(of('7').prev).toBeNull();
    expect(of('9').next).toBeNull();
  });
  test('nothing for an item not in the list', () => expect(of('4')).toEqual({ prev: null, next: null }));
});

test('sortAlbums (LIB-102): undated albums last by date', () => {
  const albums = [{ title: 'B', release_date: null }, { title: 'C', release_date: '2001-05-01T00:00:00Z' }, { title: 'A', release_date: '1999-05-01T00:00:00Z' }]
    .map((a, i) => ({ ...a, statistics: { size_on_disk: i } }));
  const by = (order: AlbumOrder) => sortAlbums(albums, order).map((a) => a.title).join('');
  expect([by('oldest'), by('newest'), by('title'), by('size')]).toEqual(['ACB', 'CAB', 'ABC', 'ACB']);
});

test('LIB-107: counts slips as the server does, and lists the closest first', () => {
  const cases: [string, string, number][] = [['godfahter', 'The Godfather', 1], ['interstelar', 'Interstellar', 1], ['spidermn', 'Spider-Man', 1], ['the godfathr', 'The Godfather', 1], ['interstal', 'Interstellar', 1],
    ['amelei', 'Amélie', 1], ['dark', 'Bark', 1], ['arc', 'Ark', Infinity], ['dune', 'Fargo', Infinity], ['godfather zzzz', 'The Godfather', Infinity], ['dark waters', 'Dark later', Infinity]];
  for (const [q, title, off] of cases) expect([q, typos(q, title)]).toEqual([q, off]);
  expect(almost([{ title: 'The Godfather Part II' }, { title: 'Dune' }, { title: 'The Godfather' }], 'godfahter').map((t) => t.title)).toEqual(['The Godfather', 'The Godfather Part II']);
  expect(almost([{ title: 'Dune' }], ' ')).toEqual([]);
});
