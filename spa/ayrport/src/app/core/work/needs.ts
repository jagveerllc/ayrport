import { ROOMS } from './rooms';

function hasWebgl2(): boolean {
  const context = document.createElement('canvas').getContext('webgl2');
  // A browser has only a few of them at a time.
  context?.getExtension('WEBGL_lose_context')?.loseContext();
  return !!context;
}

/** The format's features that not every browser has. */
const FEATURES: Record<string, () => boolean> = {
  wasm: () => typeof WebAssembly === 'object',
  webgl2: hasWebgl2,
  webgpu: () => 'gpu' in navigator,
  gamepad: () => 'getGamepads' in navigator,
  'pointer-lock': () => 'requestPointerLock' in document.documentElement,
  fullscreen: () => document.fullscreenEnabled === true,
  'background-sound': () => true,
};
/** What Ayrport answers for everybody, in the account or in the browser. */
const SERVICES = ['saves', 'settings', 'scores', 'achievements', 'person'];
/** What it answers only for somebody who is signed in. */
const MEMBERS = [ROOMS];

/** What a work needs and doesn't get here. It then can't start (VER-5). */
export function missingFor(
  requires: readonly string[] | undefined,
  { signedIn }: { signedIn: boolean }
): { missing: string[]; members: boolean } {
  const missing = (requires ?? []).filter((name) =>
    Object.hasOwn(FEATURES, name)
      ? !FEATURES[name]()
      : !SERVICES.includes(name) && !MEMBERS.includes(name)
  );
  return {
    missing,
    /** All that is missing is an account. */
    members: !missing.length && !signedIn && !!requires?.some((name) => MEMBERS.includes(name)),
  };
}
