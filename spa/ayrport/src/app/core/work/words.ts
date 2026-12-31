/** The words of a file's lists, for a person. A word that this page doesn't know is still readable. */
const WORDS: Record<string, string> = {
  // What it can be used with
  keyboard: $localize`Keyboard`,
  mouse: $localize`Mouse`,
  touch: $localize`Touch`,
  gamepad: $localize`Gamepad`,
  // What it needs, or uses when it is there
  wasm: $localize`WebAssembly`,
  webgl2: $localize`3D graphics (WebGL 2)`,
  webgpu: $localize`3D graphics (WebGPU)`,
  threads: $localize`Shared memory (threads)`,
  'pointer-lock': $localize`Catching the mouse pointer`,
  fullscreen: $localize`The full screen`,
  saves: $localize`Saving your progress`,
  settings: $localize`Saving settings`,
  scores: $localize`Scoreboards`,
  achievements: $localize`Achievements`,
  person: $localize`A name for you`,
  'background-sound': $localize`Sound that goes on behind other windows`,
  // How it is controlled, and what it offers people who need it
  fullKeyboardControl: $localize`All of it with the keyboard`,
  fullMouseControl: $localize`All of it with the mouse`,
  fullTouchControl: $localize`All of it by touch`,
  fullSwitchControl: $localize`All of it with switches`,
  fullVideoControl: $localize`All of it by camera`,
  fullVoiceControl: $localize`All of it by voice`,
  alternativeText: $localize`Text for pictures`,
  captions: $localize`Captions`,
  transcript: $localize`What is said, as text`,
  audioDescription: $localize`Spoken description of what can be seen`,
  highContrastDisplay: $localize`High contrast`,
  displayTransformability: $localize`Text and colors can be changed`,
  readingOrder: $localize`A fixed reading order`,
  structuralNavigation: $localize`Headings to move by`,
  timingControl: $localize`Time limits can be changed`,
  reducedMotion: $localize`Less motion when you ask for it`,
  // Risks
  flashing: $localize`It flashes`,
  motionSimulation: $localize`Motion that can make you dizzy`,
  sound: $localize`Sound that can be a danger`,
  noFlashingHazard: $localize`Nothing flashes`,
  noMotionSimulationHazard: $localize`No motion that can make you dizzy`,
  noSoundHazard: $localize`No sound that can be a danger`,
  unknownFlashingHazard: $localize`Flashing: not stated`,
  unknownMotionSimulationHazard: $localize`Motion: not stated`,
  unknownSoundHazard: $localize`Sound: not stated`,
  none: $localize`:nothing of this kind|:None`,
};

const NOT_STATED = $localize`Not stated`;

/** `describedMath` as “Described math”. An addition, `example.com:rooms`, stays as it is. */
export function wordFor(word: string): string {
  if (Object.hasOwn(WORDS, word)) return WORDS[word];
  if (!/^[a-z]+([A-Z][a-z]+)*$/.test(word)) return word;
  const plain = word.replace(/[A-Z]/g, (letter) => ` ${letter.toLowerCase()}`);
  return plain[0].toUpperCase() + plain.slice(1);
}

/** A list of the file as one line. `unknown` in it is a statement too: nobody has looked. */
export const wordsFor = (words: readonly string[] | undefined): string =>
  words?.length && !words.includes('unknown') ? words.map(wordFor).join(', ') : NOT_STATED;

const AUDIENCES: Record<string, string> = {
  everyone: $localize`Everyone`,
  mature: $localize`Adults (mature themes)`,
};
export const audienceFor = (audience: string): string =>
  Object.hasOwn(AUDIENCES, audience) ? AUDIENCES[audience] : NOT_STATED;

const SOUND: Record<string, string> = {
  none: $localize`It has none`,
  optional: $localize`It works without`,
  needed: $localize`It needs sound`,
};
export const soundFor = (sound: string | undefined): string | null =>
  sound && Object.hasOwn(SOUND, sound) ? SOUND[sound] : null;

/** How many files of each kind, in the order in which they are named. */
export type FileCounts = Partial<
  Record<
    'picture' | 'sound' | 'film' | 'game' | 'page' | 'text' | 'code' | 'font' | 'other',
    number
  >
>;

/** Files in numbers, such as “5 pictures, 1 sound, 3 code files”. */
export function filesFor(counts: FileCounts): string {
  const { picture, sound, film, game, page, text, code, font, other } = counts;
  const words = [
    picture && (picture === 1 ? $localize`1 picture` : $localize`${picture}:count: pictures`),
    sound && (sound === 1 ? $localize`1 sound` : $localize`${sound}:count: sounds`),
    film && (film === 1 ? $localize`1 film` : $localize`${film}:count: films`),
    // One file with everything in it: its pictures, its sounds and its code.
    game && $localize`the game itself`,
    page && (page === 1 ? $localize`1 page` : $localize`${page}:count: pages`),
    text && (text === 1 ? $localize`1 text` : $localize`${text}:count: texts`),
    code && (code === 1 ? $localize`1 code file` : $localize`${code}:count: code files`),
    font && (font === 1 ? $localize`1 typeface` : $localize`${font}:count: typefaces`),
    other && (other === 1 ? $localize`1 other file` : $localize`${other}:count: other files`),
  ];
  const line = words.filter(Boolean).join(', ');
  return line && line[0].toUpperCase() + line.slice(1);
}
