import { problemCode } from '@jagveerllc/platform/http';

/**
 * Whether the server refused something public because of the person's own profile: they have no handle, or a moderator hid
 * it. The message from the server says which.
 */
export const aboutOwnProfile = (error: unknown): boolean =>
  ['handle-needed', 'profile-hidden'].includes(problemCode(error) ?? '');
