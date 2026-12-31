import { missingFor } from './needs';
import { ROOMS } from './rooms';

it('names what a work needs and doesn’t get here', () => {
  const signedIn = { signedIn: true };
  expect(missingFor(undefined, signedIn)).toEqual({ missing: [], members: false });
  expect(missingFor(['saves', 'background-sound'], signedIn).missing).toEqual([]);
  expect(missingFor(['webgpu', 'example.com:pets', 'toString'], signedIn).missing).toEqual([
    'webgpu',
    'example.com:pets',
    'toString',
  ]);
  expect(missingFor([ROOMS], signedIn).members).toBe(false);
  expect(missingFor([ROOMS], { signedIn: false })).toEqual({ missing: [], members: true });
});
