import { Component, DOCUMENT, computed, inject, input, signal } from '@angular/core';
import { wordFor } from '@/core/work/words';
import { languageName } from '../works/listing-text';
import { type List, isList, listIn, listsIn, textIn, textsIn, withMembers } from './contents';
import { LicenseField, LinesField, PeopleField, WordChoice, fieldId } from './fields';
import { KeptMedia } from './kept-media';
import { plainCover } from './plain-cover';
import { StudioProblem } from './problem';
import { reasonOf } from './reason';
import { SOURCE } from './project';
import type { ProjectSession } from './project-session';

const LANGUAGES =
  'ar bn cs da de el en es fa fi fr he hi hu id it ja ko ms nb nl pl pt pt-BR ro ru sk sv sw ta th tr uk ur vi zh-Hans zh-Hant'.split(
    ' '
  );
const PICTURE = /\.(?:png|jpe?g|webp)$/i;
const ACCESS = {
  features:
    'none alternativeText captions transcript audioDescription displayTransformability highContrastDisplay timingControl reducedMotion',
  hazards:
    'none flashing motionSimulation sound noFlashingHazard noMotionSimulationHazard noSoundHazard',
  controls: 'fullKeyboardControl fullMouseControl fullTouchControl fullSwitchControl none',
};
const USES =
  'saves settings scores achievements person fullscreen pointer-lock gamepad background-sound webgl2 webgpu wasm threads';

/**
 * What the work says about itself, as forms over its ayr.json. Each change is in the draft at once, so nothing here has to be
 * saved. A member that has no form stays as it is.
 */
@Component({
  selector: 'app-contents-form',
  imports: [KeptMedia, LicenseField, LinesField, PeopleField, WordChoice],
  templateUrl: './contents-form.html',
})
export class ContentsForm {
  readonly session = input.required<ProjectSession>();
  private readonly page = inject(DOCUMENT).documentElement;

  protected readonly year = new Date().getFullYear();
  protected readonly id = fieldId();
  protected readonly textIn = textIn;
  protected readonly textsIn = textsIn;
  protected readonly listIn = listIn;
  protected readonly listsIn = listsIn;
  protected readonly wordFor = wordFor;
  protected readonly list = computed(() => this.session().list());
  protected readonly locked = computed(() => this.session().locked());

  private readonly paths = computed(() =>
    (this.session().project()?.files ?? [])
      .filter(({ path }) => !path.startsWith(SOURCE))
      .map(({ path }) => path)
  );
  protected readonly pictures = computed(() => this.paths().filter((path) => PICTURE.test(path)));
  protected readonly texts = computed(() =>
    this.paths().filter((path) => /\.(?:txt|md|html?)$|(?:^|\/)[A-Z]+$/.test(path))
  );
  protected readonly cover = computed(() => listIn(this.list(), 'cover'));
  protected readonly coverHash = computed(() => {
    const cover = textIn(this.cover(), 'file');
    const file = this.session()
      .project()
      ?.files.find(({ path }) => path === cover);
    return file && 'sha256' in file ? file.sha256 : '';
  });
  protected readonly coverProblem = signal('');

  protected readonly access = Object.entries(ACCESS).map(([name, words]) => ({
    name: name as keyof typeof ACCESS,
    words: words.split(' '),
    ...{
      features: { label: 'What it offers', help: 'Choose only what you know is there.' },
      hazards: {
        label: 'What can harm somebody',
        help: 'More than three flashes in a second have to be said.',
      },
      controls: { label: 'What is enough to use all of it', help: '' },
    }[name as keyof typeof ACCESS],
  }));
  protected readonly inputs = ['touch', 'mouse', 'keyboard', 'gamepad'];
  protected readonly actions = ['play', 'read', 'watch', 'listen', 'view', 'explore'];
  protected readonly categories =
    'game story poem comic picture animation music audio film lesson tool'.split(' ');
  protected readonly uses = USES.split(' ');

  protected readonly translations = computed(() =>
    Object.entries(listIn(this.list(), 'translations')).map(([language, texts]) => ({
      language,
      texts: isList(texts) ? texts : {},
    }))
  );

  protected named = (code: string) => languageName(code, this.page.lang);
  /** The languages to choose from, by their names, with one that the file has already. */
  protected languages(chosen: string, without: readonly string[] = []) {
    const known = LANGUAGES.includes(chosen) || !chosen ? LANGUAGES : [chosen, ...LANGUAGES];
    return known
      .filter((code) => !without.includes(code))
      .map((code) => ({ code, name: this.named(code) }))
      .sort((a, b) => a.name.localeCompare(b.name));
  }
  protected readonly free = computed(() =>
    this.languages('', [
      textIn(this.list(), 'language'),
      ...this.translations().map(({ language }) => language),
    ])
  );

  protected write(change: List) {
    this.session().write((list) => withMembers(list, change));
  }
  /** Changes members of a member, such as `alt` of the cover. */
  protected within(name: string, change: List) {
    this.session().write((list) =>
      withMembers(list, { [name]: withMembers(listIn(list, name), change) })
    );
  }

  protected chooseCover(file: string) {
    this.write({ cover: file ? { alt: textIn(this.cover(), 'alt'), file } : undefined });
  }
  protected addCover(field: HTMLInputElement) {
    const picture = field.files?.[0];
    field.value = '';
    if (picture) void this.putCover(picture.name, picture, '');
  }
  protected async drawCover() {
    const title = textIn(this.list(), 'title');
    const picture = await plainCover(title, textIn(this.list(), 'color'));
    await this.putCover('cover.png', picture, `The words “${title}” on a plain color.`);
  }
  private async putCover(name: string, picture: Blob, alt: string) {
    const session = this.session();
    this.coverProblem.set('');
    try {
      if (!PICTURE.test(name)) throw new StudioProblem('A cover is a PNG, JPEG or WebP picture.');
      await session.add([{ name, content: picture }]);
      this.write({ cover: { file: name.normalize('NFC'), alt } });
    } catch (error) {
      this.coverProblem.set(reasonOf(error));
    }
  }

  protected translate(language: string, change: List | undefined) {
    this.session().write((list) => {
      const all = listIn(list, 'translations');
      const texts = { title: '', description: '', ...listIn(all, language), ...change };
      return withMembers(list, {
        translations: withMembers(all, { [language]: change && texts }),
      });
    });
  }

  protected say(name: keyof typeof ACCESS, words: string[]) {
    this.within('accessibility', { [name]: words.length ? words : ['unknown'] });
  }
  protected setInputs(inputs: string[]) {
    this.within('display', { inputs });
    // A gamepad is a feature too, which the player has to allow.
    if (inputs.includes('gamepad') && !this.stateOf('gamepad')) this.setUse('gamepad', 'uses');
  }
  protected setAudience(audience: string) {
    this.within('content', { audience, notes: textsIn(listIn(this.list(), 'content'), 'notes') });
  }

  /** Whether the work needs a service or a feature, can use it, or neither (LIST-11). */
  protected stateOf(word: string): 'requires' | 'uses' | '' {
    const has = (name: string) => textsIn(this.list(), name).includes(word);
    return has('requires') ? 'requires' : has('uses') ? 'uses' : '';
  }
  protected setUse(word: string, where: string) {
    this.session().write((list) => {
      const others = (name: string) => textsIn(list, name).filter((one) => one !== word);
      return withMembers(list, {
        requires: [...others('requires'), ...(where === 'requires' ? [word] : [])],
        uses: [...others('uses'), ...(where === 'uses' ? [word] : [])],
      });
    });
  }

  protected source(at: number, change: List | null) {
    const sources = listsIn(this.list(), 'basedOn');
    const next = { title: '', creators: [{ name: '' }] };
    this.write({
      basedOn: change
        ? at < sources.length
          ? sources.map((one, i) => (i === at ? withMembers(one, change) : one))
          : [...sources, { ...next, ...change }]
        : sources.filter((_, i) => i !== at),
    });
  }
}
