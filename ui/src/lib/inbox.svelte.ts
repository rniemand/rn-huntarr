// NOTIFY-23: every message to this account, also what no device of theirs showed.
import { get } from './api';

export interface InboxMessage { id: number; kind: string; title: string; body: string; url: string; created_at: string; read: boolean }
export const inbox = $state({ unread: 0 });
export const loadUnread = async () => void (inbox.unread = (await get<{ unread: number }>('/api/messages/count')).unread);
