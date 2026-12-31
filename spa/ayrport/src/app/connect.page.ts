import { Component, DOCUMENT, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ConnectPage } from '@jagveerllc/platform/shell';
import { CopyField } from '@jagveerllc/platform/ui';
import { Instance } from '@/core/instance';

@Component({
  selector: 'app-connect-assistant-page',
  imports: [ConnectPage, CopyField, RouterLink],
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
        @if (works) {
          <p i18n>
            An assistant on your computer can also pack a folder into an .ayr file and send it with
            the command of the Ayrport format. For that, put an
            <a class="link" routerLink="/settings/api-keys">API key</a> into the variable
            AYRPORT_API_KEY.
          </p>
          <app-copy-field
            label="Upload command"
            i18n-label
            [text]="command"
            testId="upload-command"
          />
        }
      </section>
    </app-connect-page>
  `,
})
export class ConnectAssistantPage {
  private readonly instance = inject(Instance);
  protected readonly works = this.instance.opens && this.instance.has('apiKeys');
  protected readonly command = `ayrport publish work.ayr --draft --url ${inject(DOCUMENT).location.origin}`;
}
