import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { Arrival, deviceOf } from '@/core/arrival';

/** A poem or graphic counts as seen when it was open for this long. */
export const SEEN_AFTER = 3000;

/** Tells Ayrport that a published poem, graphic or track was opened, for its creator's statistics. A game says so itself. */
@Injectable({ providedIn: 'root' })
export class Opens {
  private readonly http = inject(HttpClient);
  private readonly arrival = inject(Arrival);

  count(id: string): void {
    const body = { source: this.arrival.source(id), device: deviceOf(window) };
    this.http
      .post(`/api/works/${encodeURIComponent(id)}/opens`, body, inlineErrors())
      .subscribe({ error: () => undefined }); // A missed one is only a number.
  }
}
