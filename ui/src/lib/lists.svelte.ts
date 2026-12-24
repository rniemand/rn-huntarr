// MEDIA-47: lists with a name, next to My List: this account's and those others share.
import { get } from './api';

/** owner: whose shared list it is; null for your own. items: the last added first. */
export interface NamedList { id: number; name: string; shared: boolean; owner: string | null; items: { instance_id: string; item_id: number }[] }
export const lists = $state<{ list: NamedList[] | null }>({ list: null });
export const loadLists = async () => void (lists.list = await get<NamedList[]>('/api/media/lists'));
export const isOn = (l: NamedList, instance: string, item: number) => l.items.some((i) => i.instance_id === instance && i.item_id === item);
export const sharing = (l: NamedList) => (l.owner ? `${l.owner}'s` : l.shared ? 'Shared' : '');
