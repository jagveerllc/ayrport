import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { testMade } from './asks.testing';
import type { List } from './contents';
import { MediaForm } from './media-form';
import type { ProjectSession } from './project-session';

const hash = 'a'.repeat(64);

/** How the form lets somebody say how a picture was made. */
async function render(about: List, known: boolean) {
  const session = {
    project: signal({ files: [{ path: 'fox.jpg', sha256: hash }] }),
    list: signal<List>({ files: [{ path: 'fox.jpg', ...about }] }),
    locked: signal(false),
    asks: { made: signal(new Map(known ? [[hash, { made: testMade({ sha256: hash }) }]] : [])) },
    read: () => Promise.resolve(new Blob()),
  } as unknown as ProjectSession;
  const fixture = TestBed.createComponent(MediaForm);
  fixture.componentRef.setInput('session', session);
  await fixture.whenStable();
  const element: HTMLElement = fixture.nativeElement;
  const details = element.querySelector('details')!;
  details.open = true;
  details.dispatchEvent(new Event('toggle'));
  await fixture.whenStable();
  const select = element.querySelector<HTMLSelectElement>('details select')!;
  return {
    locked: select.disabled,
    choices: [...select.options].map((one) => one.value),
    chosen: select.value,
  };
}

describe('How a picture was made', () => {
  const [byAi, partly] = ['trainedAlgorithmicMedia', 'compositeWithTrainedAlgorithmicMedia'];

  it('is up to the person, for a picture of theirs', async () => {
    const { locked, choices, chosen } = await render(
      { digitalSourceType: 'digitalCapture' },
      false
    );
    expect([locked, chosen]).toEqual([false, 'digitalCapture']);
    expect(choices).toEqual(['', 'digitalCreation', 'digitalCapture', partly, byAi]);
  });

  it('is settled for one that the AI model made here', async () => {
    expect(await render({ digitalSourceType: byAi }, true)).toMatchObject({
      locked: true,
      chosen: byAi,
    });
  });

  it('can be said again when the mark got lost, and then only that it is from AI', async () => {
    expect(await render({}, true)).toEqual({
      locked: false,
      chosen: '',
      choices: ['', partly, byAi],
    });
  });
});
