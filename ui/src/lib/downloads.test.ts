import { expect, test } from 'vitest';
import { downloadBadge, downloadTile, type Download } from './downloads.svelte';

const d = (x: Partial<Download>): Download => ({ id: 1, status: 'downloading', state: 'downloading', tracked_status: 'ok', messages: [], size: 100, size_left: 55, media_id: 1, part_id: null, episode_id: null, ...x });

test('the badge of a download', () => {
  expect(downloadBadge([])).toBeNull();
  expect(downloadBadge([d({ size_left: 90 }), d({})])).toEqual({ label: 'Downloading 45%', tone: 'warn', title: '' });
  expect(downloadBadge([d({ size: 0, size_left: 0 })])?.label).toBe('Downloading 0%');
  expect(downloadBadge([d({ status: 'queued' })])?.label).toBe('Waiting to download');
  expect(downloadBadge([d({ status: 'paused' })])?.label).toBe('Download paused at 45%');
  expect(downloadBadge([d({ status: 'completed', state: 'importPending', size_left: 0 })])?.label).toBe('Importing');
  expect(downloadBadge([d({ status: 'completed', state: 'importBlocked', tracked_status: 'warning', messages: ['No files'], size_left: 0 })]))
    .toEqual({ label: 'Downloaded, not imported', tone: 'warn', title: 'No files' });
  expect(downloadBadge([d({ status: 'failed', state: 'failedPending' })])).toMatchObject({ label: 'Download failed', tone: 'bad' });
});

test("a tile's badge counts downloads, not a season pack's episodes", () => {
  expect(downloadTile([])).toBeNull();
  expect(downloadTile([d({ id: 1, download_id: 'a' }), d({ id: 2, download_id: 'a' })])).toEqual(['Downloading 45%', 'warn']);
  expect(downloadTile([d({ id: 1, download_id: 'a' }), d({ id: 2, download_id: 'b', status: 'failed' })])).toEqual(['2 downloads', 'bad']);
});
