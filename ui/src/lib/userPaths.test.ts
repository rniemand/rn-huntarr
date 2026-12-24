import { expect, test } from 'vitest';
import { mediaHome, userPath } from './userPaths';

const id = '588ef201-5331-4831-bff0-8d4276fa2184';

test.each([
  [`/lidarr/${id}`, '/media/music'], [`/lidarr/${id}/2`, `/media/music/${id}/2`], [`/lidarr/${id}/2/21`, `/media/music/${id}/2/21`],
  [`/radarr/${id}`, '/media/movies'], [`/radarr/${id}/4`, `/media/movie/${id}/4`],
  [`/sonarr/${id}`, '/media/shows'], [`/sonarr/${id}/1`, `/media/show/${id}/1`], [`/sonarr/${id}/1/2`, `/media/show/${id}/1/2`],
  ['/settings#port', '/'], ['/users', '/'], ['/apps/sonarr', '/'], [`/lidarr/${id}/calendar`, '/'], ['/calendar', '/media/calendar'], ['/nowhere', '/'], ['/medial', '/'],
  ['/', '/'], ['/media?q=x', '/media?q=x'], [`/media/movie/${id}/4`, `/media/movie/${id}/4`], [`/watch/radarr/${id}/4`, `/watch/radarr/${id}/4`],
  ['/liked', '/liked'], ['/queues/5', '/queues/5'], ['/user', '/user'],
])('a user who opens %s gets %s', (from, to) => expect(userPath(from)).toBe(to));

test('My Media opens on Music only without movies and shows', () => {
  expect([mediaHome(['lidarr', 'radarr']), mediaHome(['lidarr']), mediaHome(['sabnzbd'])]).toEqual(['/media', '/media/music', '']);
});
