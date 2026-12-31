import type { HttpClient } from '@angular/common/http';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';

/**
 * Asks for the address of a file and hands it to the browser, which fetches it itself: it can be larger than what a page
 * holds, and go on after a break.
 */
export async function downloadFile(http: HttpClient, url: string): Promise<void> {
  const { address, name } = await firstValueFrom(
    http.post<{ address: string; name: string }>(url, null, inlineErrors())
  );
  Object.assign(document.createElement('a'), { href: address, download: name }).click();
}
