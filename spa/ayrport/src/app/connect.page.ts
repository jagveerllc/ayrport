import { Component, DOCUMENT, inject } from '@angular/core';
import { ConnectPage } from '@jagveerllc/platform/shell';
import { CopyField } from '@jagveerllc/platform/ui';
import { Instance } from '@/core/instance';

@Component({
  selector: 'app-connect-assistant-page',
  imports: [ConnectPage, CopyField],
  template: `
    <app-connect-page
      subtitle="Put what you make in a chat on Ayrport: games, stories, poems, graphics and music."
      i18n-subtitle
      access="Your assistant can search the public titles. It can also read the studio of the workspace you choose, if you are an editor there."
      i18n-access
      permissions="With the permission to write, it saves private drafts and edits listings. Nobody outside the workspace sees them. Publishing needs a separate permission and an eligible plan. Look at the preview first, then ask for it."
      i18n-permissions
      example="Write a short story about a lighthouse where I choose the way, with a drawing for each scene. Save it on Ayrport and show me the preview."
      i18n-example
    >
      <section class="card mt-4 space-y-2 p-4 text-sm leading-relaxed text-fg-2 sm:p-6">
        <h2 class="section-title" i18n>Photos, music and larger games</h2>
        <p i18n>
          Text, drawings and small games go straight from the chat into a draft. When your assistant
          can’t hand over a file, it gives you a link or a box in the chat. Add the file there, and
          it goes into the same draft. The link works for an hour, without signing in.
        </p>
        @if (games) {
          <p i18n>
            An assistant on your computer can also send a build folder with the
            <a class="link" href="/ayrport-desktop-upload.py" download>desktop uploader</a>, which
            needs Python 3.10 or later. It tells you the ID to put in place of TITLE_ID.
          </p>
          <app-copy-field
            label="Upload command"
            i18n-label
            [text]="command"
            testId="desktop-upload"
          />
        }
      </section>
    </app-connect-page>
  `,
})
export class ConnectAssistantPage {
  protected readonly games = inject(Instance).opens('game');
  protected readonly command = `python3 -I ayrport-desktop-upload.py --url ${
    inject(DOCUMENT).location.origin
  } --game TITLE_ID dist`;
}
