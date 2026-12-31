import { PlayReport, type PlayReportBody } from './play-report';

const crash = { type: 'TypeError', file: 'game.js', line: 12, column: 4 };

describe('PlayReport', () => {
  let hidden = false;
  let sent: PlayReportBody[] = [];

  const start = () => new PlayReport(window, 'explore', (body) => sent.push(body));
  const show = (visible: boolean) => {
    hidden = !visible;
    document.dispatchEvent(new Event('visibilitychange'));
  };

  beforeEach(() => {
    [hidden, sent] = [false, []];
    vi.useFakeTimers({ toFake: ['performance', 'setInterval', 'clearInterval'] });
    vi.spyOn(document, 'hidden', 'get').mockImplementation(() => hidden);
    vi.stubGlobal('matchMedia', () => ({ matches: false }));
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('counts the time on the screen and says the load time once it is known', () => {
    const report = start();
    vi.advanceTimersByTime(2_400);
    report.ready();
    vi.advanceTimersByTime(57_600);
    show(false);
    vi.advanceTimersByTime(300_000);
    show(true);
    vi.advanceTimersByTime(30_000);
    report.close();
    const common = { source: 'explore', device: 'computer', loadMilliseconds: 2_400 };
    expect(sent).toEqual([
      { ...common, seconds: 2 },
      { ...common, seconds: 60 },
      { ...common, seconds: 90 },
    ]);
    show(false);
    vi.advanceTimersByTime(3_600_000);
    expect(sent).toHaveLength(3);
  });

  it('reports a long play on the way, and a title that never says it is ready', () => {
    const report = start();
    vi.advanceTimersByTime(20 * 60_000);
    report.close();
    expect(sent.map((body) => body.seconds)).toEqual([600, 1_200, 1_200]);
    expect(sent[0]).not.toHaveProperty('loadMilliseconds');
  });

  it('sends each different error once, up to ten', () => {
    const report = start();
    report.failed(crash);
    report.failed({ ...crash });
    report.ready();
    for (let line = 100; line < 120; line++) report.failed({ ...crash, line });
    report.close();
    expect(sent[0].errors).toEqual([crash]);
    expect(sent[1].errors).toHaveLength(9);
  });

  it('tells a phone from a tablet by its screen', () => {
    vi.stubGlobal('matchMedia', () => ({ matches: true }));
    for (const [width, height, device] of [
      [844, 390, 'phone'],
      [820, 1180, 'tablet'],
    ] as const) {
      vi.stubGlobal('screen', { width, height });
      sent = [];
      start().close();
      expect(sent[0].device).toBe(device);
    }
  });
});
