// The preview is what the member approves: every byte of title, description and link is on screen,
// as text, with invisible characters spelled out and nothing cut.
import { TestBed } from '@angular/core/testing';
import type { TrackerIssuePreviewDto } from '@evidgate/sdk';
import { toFilingPreview } from './filing-model';
import { FilingPreviewComponent } from './filing-preview.component';

const LONG = 'x'.repeat(10_240);

function heading(text: string): unknown {
  return { type: 'heading', attrs: { level: 3 }, content: [{ type: 'text', text }] };
}

function paragraph(text: string): unknown {
  return { type: 'paragraph', content: [{ type: 'text', text }] };
}

async function render(over: Partial<TrackerIssuePreviewDto>): Promise<HTMLElement> {
  const fixture = TestBed.createComponent(FilingPreviewComponent);
  fixture.componentRef.setInput(
    'preview',
    toFilingPreview('c1', {
      provider: 'jira_cloud',
      title: 'T',
      description: '',
      evidence_url: 'https://evidgate.test/e',
      content_hash: 'h',
      ...over,
    }),
  );
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

function blockTexts(root: HTMLElement): string[] {
  return [...root.querySelectorAll('[data-filing-description] bdi')].map(
    (node) => node.textContent,
  );
}

describe('FilingPreviewComponent', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('shows every ADF heading and paragraph in full, markup and breaks as text', async () => {
    const lines = [
      '<img src=x onerror=alert(1)> **bold** [a](javascript:1)',
      'a\n\tb',
      '  ',
      '',
      LONG,
    ];
    const description = JSON.stringify({
      type: 'doc',
      version: 1,
      content: [heading('Steps'), ...lines.map(paragraph)],
    });

    const root = await render({ description });

    expect(blockTexts(root)).toEqual(['Steps', ...lines]);
    expect(root.querySelectorAll('[data-filing-description] h4')).toHaveLength(1);
    expect(root.querySelector('img, a')).toBeNull();
    expect(root.querySelector('[data-filing-escaped]')).toBeNull();
  });

  it('keeps double spaces in the title as written', async () => {
    const root = await render({ title: 'Two  spaces' });

    const title = root.querySelector('[data-filing-title]');
    expect(title?.classList.contains('whitespace-pre-wrap')).toBe(true);
    expect(title?.querySelector('bdi')?.textContent).toBe('Two  spaces');
  });

  it('spells out bidi, zero-width, control and line-separator characters everywhere', async () => {
    const root = await render({
      title: 'a\u202Eb\nc',
      description: JSON.stringify({
        type: 'doc',
        version: 1,
        content: [paragraph('d\u200Be\u0007f\u2028g\r\nh')],
      }),
      evidence_url: 'https://evidgate.test/e\u2066',
    });

    expect(root.querySelector('[data-filing-title] bdi')?.textContent).toBe('a⟨U+202E⟩b⟨U+000A⟩c');
    expect(blockTexts(root)).toEqual(['d⟨U+200B⟩e⟨U+0007⟩f⟨U+2028⟩g⟨U+000D⟩\nh']);
    expect(root.querySelector('[data-filing-link] bdi')?.textContent).toBe(
      'https://evidgate.test/e⟨U+2066⟩',
    );
    expect(root.querySelector('[data-filing-escaped]')).not.toBeNull();
  });

  it.each([
    [
      'an ADF node outside the closed set',
      { description: JSON.stringify({ type: 'doc', version: 1, content: [{ type: 'rule' }] }) },
    ],
    ['Linear Markdown', { provider: 'linear' as const, description: '## Steps\n\n<b>1</b>  \n' }],
  ])('shows %s as the raw string', async (_case, dto) => {
    const root = await render(dto);

    expect(blockTexts(root)).toEqual([dto.description]);
    expect(root.querySelector('[data-filing-raw]')).not.toBeNull();
    expect(root.querySelector('b')).toBeNull();
  });
});
