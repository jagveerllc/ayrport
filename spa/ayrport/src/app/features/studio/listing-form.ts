import { type Labels, labelKeys, titleLabels } from '@/core/labels';
import { INPUT_DEVICES, DISPLAY_MODES, chosenOf } from '@/features/games/game-card';
import { audienceOf, type StudioGame } from './studio-game';
import { priceCents, priceText } from './studio-sale';

/** The listing details a publisher edits, besides a story's own. Tags and the price are the text of their box, labels as an address has them. */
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
    | 'paid'
  >
> & { tags: string; labels: readonly string[]; price: string };

/** `labels` are those that this instance has for the kind of title. */
export function listingForm(game: StudioGame | null, labels: Labels): ListingForm {
  return {
    title: game?.title ?? '',
    description: game?.description ?? '',
    audience: game ? audienceOf(game) : 'Public',
    paid: game?.paid ?? false,
    price: priceText(game?.price),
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

/** What saving the form sends. The price is only there when it changed: just an owner can change it. */
export function listingBody({ paid, price, ...form }: ListingForm, base: StudioGame) {
  return {
    ...form,
    ...((paid !== !!base.paid || price.trim() !== priceText(base.price)) && {
      paid,
      price: priceCents(price) ?? 0,
    }),
    // Everyone can find a paid title. Only buyers open all of it.
    audience: paid ? ('Public' as const) : form.audience,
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
