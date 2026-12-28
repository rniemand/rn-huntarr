// MEDIA-47: lists with a name, next to My List: this account's and those others share.
import { get } from './api';
import type { ListRules } from './autoList';
import { sharingText } from './sharing';

/** rules: MEDIA-94: it fills itself. owner: whose shared list it is; null for your own. items: in its own order when it has one (MEDIA-68), else the last added first. */
/** MEDIA-100: how a list plays: '': one title after the other; else as a channel: another title after each episode, a show going on in order or with any episode. */
export type Mix = '' | 'order' | 'random';
export interface NamedList { id: number; name: string; shared: boolean; shared_with: number[] | null; owner: string | null; ordered: boolean; rules: ListRules | null; mix: Mix; items: { instance_id: string; item_id: number }[] }
export const lists = $state<{ list: NamedList[] | null }>({ list: null });
export const loadLists = async () => void (lists.list = await get<NamedList[]>('/api/media/lists'));
/** MEDIA-68: what a list plays after this title (its movie or show), or first; null: there is nothing left to watch. list: 0 is My List. */
export interface NextOnList { app: 'sonarr' | 'radarr'; instance_id: string; item_id: number; title: string; detail: string | null; mixed: boolean } // mixed: MEDIA-100: it comes before the show's own next episode
export const nextOnList = async (list: number, after?: { instance: string; item: number }) =>
  (await get<NextOnList | undefined>(`/api/media/lists/${list}/next${after ? `?instance_id=${after.instance}&item_id=${after.item}` : ''}`)) ?? null;
export const isOn = (l: NamedList, instance: string, item: number) => l.items.some((i) => i.instance_id === instance && i.item_id === item);
export const sharing = sharingText;
