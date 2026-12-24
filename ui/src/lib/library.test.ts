import { describe, expect, test } from 'vitest';
import { findTitles, neighbours } from './library';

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
