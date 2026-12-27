import { pageNumbers } from './studio-pager';

describe('pageNumbers', () => {
  const shown = (page: number, pages: number) =>
    pageNumbers(page, pages)
      .map((number) => number ?? '…')
      .join(' ');

  it('shows every page of a short list', () => {
    expect(shown(1, 1)).toBe('1');
    expect(shown(4, 7)).toBe('1 2 3 4 5 6 7');
  });

  it('shows the first, the last and those around the current one of a long list', () => {
    expect(shown(1, 46)).toBe('1 2 3 4 5 … 46');
    expect(shown(4, 46)).toBe('1 2 3 4 5 … 46');
    expect(shown(5, 46)).toBe('1 … 4 5 6 … 46');
    expect(shown(42, 46)).toBe('1 … 41 42 43 … 46');
    expect(shown(43, 46)).toBe('1 … 42 43 44 45 46');
    expect(shown(46, 46)).toBe('1 … 42 43 44 45 46');
    expect(shown(4, 8)).toBe('1 2 3 4 5 … 8');
    expect(shown(5, 8)).toBe('1 … 4 5 6 7 8');
  });
});
