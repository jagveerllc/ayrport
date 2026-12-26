import { type Labels, labelKeys, titleLabels } from '@/core/labels';
import { INPUT_DEVICES, DISPLAY_MODES, chosenOf } from '@/features/games/game-card';
import type { StudioGame } from './studio-game';

/** The listing details a publisher edits, besides a story's own. Tags are the text of the box, labels as an address has them. */
export type ListingForm = Required<
  Pick<
    StudioGame,
    | 'title'
    | 'description'
    | 'audience'
    | 'controls'
    | 'inputDevices'
    | 'mobileFriendly'
    | 'displayMode'
    | 'suitability'
    | 'contentNotes'
    | 'supportUrl'
    | 'color'
  >
> & { tags: string; labels: readonly string[] };

/** `labels` are those that this instance has for the kind of title. */
export function listingForm(game: StudioGame | null, labels: Labels): ListingForm {
  return {
    title: game?.title ?? '',
    description: game?.description ?? '',
    audience: game?.audience ?? 'Private',
    labels: labels.chosen(labelKeys(game?.labels)),
    controls: game?.controls ?? '',
    inputDevices: chosenOf(INPUT_DEVICES, game?.inputDevices).map((option) => option.key),
    mobileFriendly: game?.mobileFriendly ?? false,
    displayMode: DISPLAY_MODES.find((mode) => mode.key === game?.displayMode)?.key ?? 'wide',
    suitability: game?.suitability ?? 'general',
    contentNotes: game?.contentNotes ?? '',
    supportUrl: game?.supportUrl ?? '',
    color: game?.color ?? '',
    tags: (game?.tags ?? []).join(', '),
  };
}

/** The fields of the form that differ from `base`. */
export function listingEdits(
  form: ListingForm,
  base: StudioGame,
  labels: Labels
): Partial<ListingForm> {
  const before = listingForm(base, labels);
  return Object.fromEntries(
    Object.entries(form).filter(
      ([field, value]) => String(value) !== String(before[field as keyof ListingForm])
    )
  );
}

/** What saving the form sends. */
export function listingBody(form: ListingForm) {
  return {
    ...form,
    title: form.title.trim(),
    description: form.description.trim(),
    controls: form.controls.trim(),
    contentNotes: form.contentNotes.trim(),
    supportUrl: form.supportUrl.trim(),
    labels: titleLabels(form.labels),
    tags: form.tags
      .split(',')
      .map((tag) => tag.trim())
      .filter(Boolean),
  };
}
