import { DOCUMENT, NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, input } from '@angular/core';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { audienceFor, filesFor, soundFor, wordFor, wordsFor } from '@/core/work/words';
import { languageName } from './listing-text';
import type { WorkFile, WorkLicense } from './work-view';

/** An address that a link of a file may lead to, and nothing for any other. */
const webAddress = (address: string | undefined): string | null =>
  address && /^https?:\/\//i.test(address) && URL.canParse(address) ? address : null;

/**
 * What the maker of a work says about it in its file, on the title's page: who made it, its license, whom it is for, and
 * how it can be used. All of it is somebody's word, so it stands here as that, and as plain text.
 */
@Component({
  selector: 'app-work-statement',
  imports: [NgTemplateOutlet, RegionDatePipe],
  host: { class: 'block' },
  template: `
    @let said = file();
    <ng-template #license let-license>
      @if (nameOf(license); as name) {
        <bdi>{{ name }}</bdi>
      } @else {
        <ng-container i18n>Not stated</ng-container>
      }
    </ng-template>
    <ng-template #people let-people>
      @for (one of people; track $index) {
        <span class="block">
          @if (web(one.homepage); as address) {
            <a class="link" [href]="address" target="_blank" [rel]="rel"
              ><bdi>{{ one.name }}</bdi></a
            >
          } @else {
            <bdi>{{ one.name }}</bdi>
          }
          @if (one.role) {
            &ngsp;<span class="font-normal text-fg-2"
              >· <bdi [attr.lang]="said.language">{{ one.role }}</bdi></span
            >
          }
        </span>
      }
    </ng-template>

    <section aria-labelledby="statement" data-testid="work-statement">
      <h2 id="statement" class="section-title" i18n>What the maker says</h2>
      <p class="mt-1 mb-4 text-fg-3" i18n>This comes with the file, and nobody has checked it.</p>
      <dl class="title-facts">
        <div data-testid="work-creators">
          <dt i18n>Made by</dt>
          <dd>
            <ng-container
              [ngTemplateOutlet]="people"
              [ngTemplateOutletContext]="{ $implicit: said.creators }"
            />
          </dd>
        </div>
        <div data-testid="work-license">
          <dt i18n>License</dt>
          <dd>
            <ng-container
              [ngTemplateOutlet]="license"
              [ngTemplateOutletContext]="{ $implicit: said.license }"
            />
            @if (said.license?.text; as text) {
              <a class="link block" [href]="text" target="_blank" [rel]="rel" i18n>Read it</a>
            }
            @if (!said.license) {
              <span class="block font-normal text-fg-2" i18n>It is here for you to enjoy.</span>
            }
          </dd>
        </div>
        @if (said.copyright) {
          <div>
            <dt i18n>Copyright</dt>
            <dd>
              <bdi>{{ said.copyright }}</bdi>
            </dd>
          </div>
        }
        @if (said.files?.byAi; as made) {
          <div>
            <dt i18n>Made with AI</dt>
            <dd>{{ count(made) }}</dd>
          </div>
        }
        @if (said.files?.partlyByAi; as made) {
          <div>
            <dt i18n>Partly made with AI</dt>
            <dd>{{ count(made) }}</dd>
          </div>
        }
        @if (said.files?.credits; as credits) {
          <div>
            <dt i18n>Single files</dt>
            <dd>
              @for (credit of credits; track $index) {
                <div class="not-first:mt-2">
                  {{ count(credit.files) }}
                  <div class="font-normal text-fg-2">
                    @if (credit.creators) {
                      <ng-container
                        [ngTemplateOutlet]="people"
                        [ngTemplateOutletContext]="{ $implicit: credit.creators }"
                      />
                    }
                    @if (credit.copyright) {
                      <bdi class="block">{{ credit.copyright }}</bdi>
                    }
                    @if (credit.license) {
                      <ng-container i18n>License:</ng-container>&ngsp;
                      <ng-container
                        [ngTemplateOutlet]="license"
                        [ngTemplateOutletContext]="{ $implicit: credit.license }"
                      />
                    }
                    @if (addressesOf(credit.origins); as origins) {
                      <details>
                        <summary class="min-h-6 cursor-pointer py-1" i18n>
                          Where this is from
                        </summary>
                        <ul class="grid gap-2">
                          @for (address of origins; track address) {
                            <li>
                              <a
                                class="link inline-block min-h-6 break-all"
                                [href]="address"
                                target="_blank"
                                [rel]="rel"
                                >{{ address }}</a
                              >
                            </li>
                          }
                        </ul>
                      </details>
                    }
                  </div>
                </div>
              }
              @if (said.files?.more; as more) {
                <p class="mt-2 font-normal text-fg-2">{{ moreOf(more) }}</p>
              }
            </dd>
          </div>
        }
        <div>
          <dt i18n>Language</dt>
          <dd>{{ language() }}</dd>
        </div>
        <div>
          <dt i18n>For</dt>
          <dd>{{ audience() }}</dd>
        </div>
        @if (said.display?.inputs?.length) {
          <div>
            <dt i18n>Used with</dt>
            <dd>{{ words(said.display!.inputs) }}</dd>
          </div>
        }
        @if (sound(); as sound) {
          <div>
            <dt i18n>Sound</dt>
            <dd>{{ sound }}</dd>
          </div>
        }
        @if (said.requires?.length) {
          <div>
            <dt i18n>Needs</dt>
            <dd>{{ words(said.requires) }}</dd>
          </div>
        }
        <div data-testid="work-hazards">
          <dt i18n>Risks</dt>
          <dd>{{ words(said.accessibility.hazards) }}</dd>
        </div>
        <div data-testid="work-access">
          <dt i18n>Accessibility</dt>
          <dd>
            {{ words(said.accessibility.features) }}
            @if (stated(said.accessibility.controls)) {
              <span class="block">{{ words(said.accessibility.controls) }}</span>
            }
            @if (said.accessibility.summary; as summary) {
              <span class="block font-normal whitespace-pre-line text-fg-2"
                ><bdi [attr.lang]="said.language">{{ summary }}</bdi></span
              >
            }
          </dd>
        </div>
        @if (said.basedOn?.length) {
          <div data-testid="work-based-on">
            <dt i18n>Made from</dt>
            <dd>
              @for (source of said.basedOn; track $index) {
                <span class="block not-first:mt-2">
                  @if (web(source.homepage); as address) {
                    <a class="link" [href]="address" target="_blank" [rel]="rel"
                      ><bdi>{{ source.title }}</bdi></a
                    >
                  } @else {
                    <bdi>{{ source.title }}</bdi>
                  }
                  <span class="block font-normal text-fg-2">
                    <ng-container
                      [ngTemplateOutlet]="people"
                      [ngTemplateOutletContext]="{ $implicit: source.creators }"
                    />
                    <ng-container i18n>License:</ng-container>&ngsp;
                    <ng-container
                      [ngTemplateOutlet]="license"
                      [ngTemplateOutletContext]="{ $implicit: source.license }"
                    />
                  </span>
                </span>
              }
            </dd>
          </div>
        }
        <div>
          <dt i18n>Version</dt>
          <dd data-testid="work-version">
            <bdi>{{ said.version }}</bdi>
            @if (said.date) {
              &ngsp;<span class="font-normal text-fg-2"
                >· {{ said.date | regionDate: { dateStyle: 'long', timeZone: 'UTC' } }}</span
              >
            }
          </dd>
        </div>
        @if (web(said.homepage); as address) {
          <div>
            <dt i18n>Website</dt>
            <dd>
              <a class="link" [href]="address" target="_blank" [rel]="rel">{{ hostOf(address) }}</a>
            </dd>
          </div>
        }
      </dl>
    </section>
  `,
})
export class WorkStatement {
  readonly file = input.required<WorkFile>();
  protected readonly rel = 'noopener noreferrer nofollow';
  protected readonly web = webAddress;
  protected readonly words = wordsFor;
  protected readonly count = filesFor;
  private readonly page = inject(DOCUMENT).documentElement.lang;
  protected readonly language = computed(() => languageName(this.file().language, this.page));
  protected readonly audience = computed(() => audienceFor(this.file().content.audience));
  protected readonly sound = computed(() => soundFor(this.file().display?.sound));
  protected readonly stated = (names: readonly string[] | undefined) =>
    !!names?.length && !names.includes('unknown') && wordsFor(names) !== wordFor('none');
  protected readonly nameOf = (license: WorkLicense | undefined) =>
    [license?.name, license?.spdx].filter(Boolean).join(', ');
  protected readonly addressesOf = (addresses: readonly string[] | undefined) => {
    const all = (addresses ?? []).map(webAddress).filter((address) => address !== null);
    return all.length ? all : null;
  };
  protected readonly moreOf = (count: number) =>
    count === 1
      ? $localize`And one more in the file.`
      : $localize`And ${count}:count: more in the file.`;
  protected readonly hostOf = (address: string) => new URL(address).host;
}
