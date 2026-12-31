import { type Labels, labelKeys, titleLabels } from '@/core/labels';
import { audienceOf, type StudioWork } from './studio-work';
import { priceCents, priceText } from './studio-sale';

/** What a publisher decides about a title here. The price is the text of its box, labels are as an address has them. */
export type ListingForm = Required<Pick<StudioWork, 'audience' | 'supportUrl' | 'paid'>> & {
  labels: readonly string[];
  price: string;
};

/** `labels` are those that this instance has for the kind of title. */
export function listingForm(work: StudioWork | null, labels: Labels): ListingForm {
  return {
    audience: work ? audienceOf(work) : 'Public',
    paid: work?.paid ?? false,
    price: priceText(work?.price),
    labels: labels.chosen(labelKeys(work?.labels)),
    supportUrl: work?.supportUrl ?? '',
  };
}

/** The fields of the form that differ from `base`. */
export function listingEdits(
  form: ListingForm,
  base: StudioWork,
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
export function listingBody({ paid, price, ...form }: ListingForm, base: StudioWork) {
  return {
    ...((paid !== !!base.paid || price.trim() !== priceText(base.price)) && {
      paid,
      price: priceCents(price) ?? 0,
    }),
    // Everyone can find a paid title. Only buyers open all of it.
    audience: paid ? ('Public' as const) : form.audience,
    supportUrl: form.supportUrl.trim(),
    labels: titleLabels(form.labels),
  };
}
