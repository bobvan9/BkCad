import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import {
  signatureBlock, withSignature, withHtmlSignature, isSignatureOnly, signatureSpec,
  hasRichSignature, signatureHtmlStart, signatureFromSettings, SIGNATURE_LOGO_CID,
} from '../src/lib/compose.js';
import { createHostSettings } from '../src/lib/hostprefs.js';
import { openCompose } from '../src/ui/compose.js';
import { openSignatureDialog } from '../src/ui/signature.js';

/**
 * The signature: where it goes into a message, and the dialog it is set in.
 */

describe('signatureBlock', () => {
  it('is nothing for no signature', () => {
    expect(signatureBlock('')).toBe('');
    expect(signatureBlock('   \n ')).toBe('');
    expect(signatureBlock(undefined)).toBe('');
  });

  it('puts the signature under the standard separator', () => {
    expect(signatureBlock('Ana\nPuter')).toBe('\n\n-- \nAna\nPuter');
  });

  it('normalises line endings and trims the edges', () => {
    expect(signatureBlock('\r\nAna\r\nPuter\r\n')).toBe('\n\n-- \nAna\nPuter');
  });
});

describe('withSignature', () => {
  it('leaves a body alone when there is no signature', () => {
    expect(withSignature('hello', '')).toBe('hello');
    expect(withSignature('', '')).toBe('');
  });

  it('is the whole body of a new message', () => {
    expect(withSignature('', 'Ana')).toBe('\n\n-- \nAna');
  });

  it('goes above the quoted text of a reply, with the caret room kept in front', () => {
    const quoted = '\n\nOn Monday, Leo wrote:\n> hi';
    expect(withSignature(quoted, 'Ana')).toBe('\n\n-- \nAna\n\nOn Monday, Leo wrote:\n> hi');
  });

  it('separates itself from a body that does not start on a new line', () => {
    expect(withSignature('---------- Forwarded message ----------', 'Ana'))
      .toBe('\n\n-- \nAna\n---------- Forwarded message ----------');
  });
});

describe('withHtmlSignature', () => {
  const quote = '<div>On Monday, Leo wrote:</div><blockquote>hi</blockquote>';

  it('opens with two blank paragraphs and no signature when there is none', () => {
    expect(withHtmlSignature(quote, ''))
      .toBe(`<div><br></div><div><br></div>${quote}`);
  });

  it('puts the signature below the blank paragraphs and above the quote', () => {
    expect(withHtmlSignature(quote, 'Ana'))
      .toBe(`<div><br></div><div><br></div><div>-- </div><div>Ana</div><div><br></div>${quote}`);
  });

  it('escapes the signature as text', () => {
    expect(withHtmlSignature(quote, 'A <b>&</b>'))
      .toContain('<div>A &lt;b&gt;&amp;&lt;/b&gt;</div>');
  });
});

describe('isSignatureOnly', () => {
  it('stays linear on a long run of spaces', () => {
    const start = performance.now();
    expect(isSignatureOnly(`a${' '.repeat(16000)}x`, 'sig')).toBe(false);
    expect(isSignatureOnly('-- \nAna   \n', 'Ana')).toBe(true);
    expect(performance.now() - start).toBeLessThan(1000);
  });

  it('recognises a body that is nothing but the signature', () => {
    expect(isSignatureOnly('\n\n-- \nAna', 'Ana')).toBe(true);
    // A draft saved before the editor kept the separator's space holds `--`.
    expect(isSignatureOnly('--\nAna', 'Ana')).toBe(true);
  });

  it('is false once anything has been written', () => {
    expect(isSignatureOnly('hi\n\n-- \nAna', 'Ana')).toBe(false);
    expect(isSignatureOnly('', 'Ana')).toBe(false);
    expect(isSignatureOnly('-- \nAna', '')).toBe(false);
  });
});

describe('rich signatures', () => {
  const PNG = Uint8Array.from([
    0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 9, 8, 7, 6,
  ]);
  const rich = {
    text: 'Ana\nPuter',
    fontFamily: 'Microsoft YaHei',
    fontSize: 16,
    color: '#1967d2',
    bold: true,
    logo: { name: 'logo.png', type: 'image/png', bytes: PNG },
  };

  it('normalises the preset style and logo, dropping unsafe values', () => {
    expect(hasRichSignature(rich)).toBe(true);
    expect(hasRichSignature('Ana')).toBe(false);
    const spec = signatureSpec(rich);
    expect(spec).toMatchObject({
      text: 'Ana\nPuter', fontFamily: 'Microsoft YaHei', fontSize: '16px',
      color: '#1967d2', bold: true,
    });
    expect(spec.logo).toMatchObject({ name: 'logo.png', type: 'image/png' });
    expect([...spec.logo.bytes]).toEqual([...PNG]);

    const bad = signatureSpec({
      text: 'Ana', fontFamily: 'x; background: url(y)', fontSize: 400,
      color: 'red', bold: false, logo: { name: 'x.png', data: 'not base64' },
    });
    expect(bad).toEqual({
      text: 'Ana', fontFamily: '', fontSize: '', color: '', bold: false, logo: null,
    });
    expect(signatureSpec('')).toBe(null);
  });

  it('puts the style and logo into the HTML signature', () => {
    expect(signatureBlock(rich)).toBe('\n\n-- \nAna\nPuter');
    const html = signatureHtmlStart(rich);
    expect(html).toContain('<div><br></div><div><br></div><div>-- </div>');
    expect(html).not.toContain('quote');
    expect(html).toMatch(/<div style="[^"]*font-family: Microsoft YaHei[^"]*">Ana<\/div>/);
    expect(html).toContain('font-size: 16px');
    expect(html).toContain('color: #1967d2');
    expect(html).toContain('font-weight: bold');
    expect(html).toContain(`src="cid:${SIGNATURE_LOGO_CID}"`);
    expect(html).toContain(`data-inline-id="${SIGNATURE_LOGO_CID}"`);
    expect(html).toContain('alt="logo.png"');
    const signed = withHtmlSignature('<div>quote</div>', rich);
    const quoteAt = signed.indexOf('<div>quote</div>');
    expect(quoteAt).toBeGreaterThan(signed.indexOf('Ana'));
    expect(signed.slice(quoteAt)).toBe('<div>quote</div>');
    expect(signed).toContain(`src="cid:${SIGNATURE_LOGO_CID}"`);
    expect(isSignatureOnly('-- \nAna\nPuter\n[logo.png]', rich)).toBe(true);
    expect(isSignatureOnly('hi\n-- \nAna\nPuter\n[logo.png]', rich)).toBe(false);
  });

  it('reads the host signature format from settings', () => {
    const data = btoa(String.fromCharCode(...PNG));
    const settings = createHostSettings({
      signature: 'Ana',
      signatureFormat: {
        fontFamily: 'Arial, Helvetica, sans-serif',
        fontSize: 16,
        color: '#c5221f',
        bold: true,
        logo: { name: 'logo.png', type: 'image/png', data },
      },
    });
    const signature = signatureFromSettings(settings);
    expect(signature).toMatchObject({
      text: 'Ana', fontFamily: 'Arial, Helvetica, sans-serif',
      fontSize: '16px', color: '#c5221f', bold: true,
    });
    expect(signature.logo.name).toBe('logo.png');
    expect([...signature.logo.bytes]).toEqual([...PNG]);
    expect(signatureFromSettings(createHostSettings({ signature: 'Ana' }))).toBe('Ana');
    expect(signatureFromSettings(createHostSettings({}))).toBe('');
  });

  it('starts a new message with the formatted signature and inline logo', () => {
    const drafts = draftStore();
    const modal = openCompose({
      username: 'me', mailPath: '/me/.mail', prefill: null, drafts, signature: rich,
    });
    const body = modal.panel.querySelector('.rte-body');
    const styled = [...body.querySelectorAll('div')].find((node) => node.textContent === 'Ana');
    expect(styled.getAttribute('style')).toContain('font-family: Microsoft YaHei');
    expect(styled.getAttribute('style')).toContain('font-size: 16px');
    expect(styled.getAttribute('style')).toContain('color: #1967d2');
    expect(styled.getAttribute('style')).toContain('font-weight: bold');
    const img = body.querySelector('img');
    expect(img.getAttribute('data-inline-id')).toBe(SIGNATURE_LOGO_CID);
    expect(img.getAttribute('src')).toMatch(/^(blob:|data:image\/png;base64,)/);

    body.firstChild.textContent = 'hello';
    body.dispatchEvent(new Event('input', { bubbles: true }));
    modal.close();
    expect(drafts.count).toBe(1);
    const html = drafts.list()[0].html;
    expect(html).toContain(`<img src="cid:${SIGNATURE_LOGO_CID}" alt="logo.png"`);
    expect(html).toContain('font-family: Microsoft YaHei');
    expect(drafts.list()[0].inlineImages).toBe(1);
  });

  it('puts the rich signature above the quoted text of a reply', () => {
    const modal = openCompose({
      username: 'me', mailPath: '/me/.mail',
      prefill: { kind: 'reply', to: 'leo@example.com', subject: 'Re: hi', body: '\n\nOn Monday, Leo wrote:\n> hi' },
      drafts: draftStore(),
      signature: rich,
    });
    const body = modal.panel.querySelector('.rte-body');
    const styled = [...body.querySelectorAll('div')].find((node) => node.textContent === 'Ana');
    expect(styled.getAttribute('style')).toContain('font-family: Microsoft YaHei');
    expect(styled.getAttribute('style')).toContain('font-size: 16px');
    expect(body.querySelector('img').getAttribute('data-inline-id')).toBe(SIGNATURE_LOGO_CID);
    expect(body.querySelector('blockquote').textContent).toBe('hi');
    const html = body.innerHTML;
    expect(html.indexOf('Ana')).toBeLessThan(html.indexOf('On Monday, Leo wrote:'));
    expect(html.indexOf('On Monday, Leo wrote:')).toBeLessThan(html.indexOf('<blockquote>'));
    modal.close(true);
  });

  it('leaves no draft behind when a rich-signed message is closed untouched', () => {
    const drafts = draftStore();
    const modal = openCompose({
      username: 'me', mailPath: '/me/.mail', prefill: null, drafts, signature: rich,
    });
    modal.close();
    expect(drafts.count).toBe(0);
  });
});

// -- in the dialog -------------------------------------------------------------------

const draftStore = () => {
  const held = new Map();
  return {
    list: () => [...held.values()],
    get: (id) => held.get(id) ?? null,
    get count() { return held.size; },
    save(draft) {
      held.set(draft.id, draft);
      return true;
    },
    remove(id) {
      return held.delete(id);
    },
  };
};

const bodyText = (modal) => modal.panel.querySelector('.rte-body').textContent;
const lines = (modal) => [...modal.panel.querySelectorAll('.rte-body > div')]
  .map((node) => node.textContent);

beforeEach(() => {
  globalThis.puter = { ui: {}, fs: {}, APIOrigin: 'https://api.example', authToken: 't' };
});

afterEach(() => {
  document.querySelectorAll('.modal-root').forEach((node) => node.remove());
  delete globalThis.puter;
});

describe('the compose dialog with a signature', () => {
  it('starts a new message with the signature at the foot', () => {
    const modal = openCompose({
      username: 'me', mailPath: '/me/.mail', prefill: null, drafts: draftStore(),
      signature: 'Ana\nPuter',
    });
    expect(lines(modal)).toEqual(['', '', '-- ', 'Ana', 'Puter']);
    modal.close(true);
  });

  it('puts the signature between the answer and the quoted text of a reply', () => {
    const modal = openCompose({
      username: 'me', mailPath: '/me/.mail',
      prefill: { kind: 'reply', to: 'leo@example.com', subject: 'Re: hi', body: '\n\nOn Monday, Leo wrote:\n> hi' },
      drafts: draftStore(),
      signature: 'Ana',
    });
    expect(lines(modal)).toEqual(['', '', '-- ', 'Ana', '', 'On Monday, Leo wrote:']);
    // The quoted line itself is a blockquote, under the signature.
    expect(modal.panel.querySelector('.rte-body blockquote').textContent).toBe('hi');
    modal.close(true);
  });

  it('puts the signature above an HTML forward header', () => {
    const modal = openCompose({
      username: 'me', mailPath: '/me/.mail',
      prefill: {
        kind: 'forward', to: '', subject: 'Fwd: hi',
        html: '<div>---------- Forwarded message ----------</div><div>From: Leo</div>'
          + '<blockquote><div>hi</div></blockquote>',
      },
      drafts: draftStore(),
      signature: 'Ana',
    });
    expect(lines(modal)).toEqual(['', '', '-- ', 'Ana', '', '---------- Forwarded message ----------', 'From: Leo']);
    expect(modal.panel.querySelector('.rte-body blockquote').textContent).toBe('hi');
    modal.close(true);
  });

  it('does not sign a resumed draft a second time', () => {
    const drafts = draftStore();
    const draft = {
      id: 'd1', updated: 1, attachments: 0, domain: 'puter.email', to: 'a@b.co', cc: '',
      subject: 's', body: 'so far\n\n-- \nAna', html: '', inReplyTo: '', references: '',
    };
    drafts.save(draft);
    const modal = openCompose({
      username: 'me', mailPath: '/me/.mail', prefill: null, drafts, draft, signature: 'Ana',
    });
    expect(bodyText(modal)).toBe('so far-- Ana');
    modal.close(true);
  });

  it('sends nothing but the message when there is no signature', () => {
    const modal = openCompose({
      username: 'me', mailPath: '/me/.mail', prefill: null, drafts: draftStore(),
    });
    expect(bodyText(modal)).toBe('');
    modal.close(true);
  });

  it('leaves no draft behind when a signed message is closed untouched', () => {
    const drafts = draftStore();
    const modal = openCompose({
      username: 'me', mailPath: '/me/.mail', prefill: null, drafts, signature: 'Ana',
    });
    modal.close();
    expect(drafts.count).toBe(0);
    expect(document.querySelector('.modal-root')).toBe(null);
  });

  it('does not sign an unsubscribe request, whose body belongs to the list', () => {
    const modal = openCompose({
      username: 'me', mailPath: '/me/.mail', signature: 'Ana',
      prefill: { kind: 'unsubscribe', to: 'leave@list.example', subject: 'unsubscribe', body: 'TOKEN-123' },
    });
    expect(bodyText(modal)).toBe('TOKEN-123');
    modal.close(true);
  });

  it('keeps a draft once something has been written above the signature', () => {
    const drafts = draftStore();
    const modal = openCompose({
      username: 'me', mailPath: '/me/.mail', prefill: null, drafts, signature: 'Ana',
    });
    const body = modal.panel.querySelector('.rte-body');
    body.firstChild.textContent = 'hello';
    body.dispatchEvent(new Event('input', { bubbles: true }));
    modal.close();
    expect(drafts.count).toBe(1);
    expect(drafts.list()[0].body).toBe('hello\n\n-- \nAna');
  });
});

describe('the signature dialog', () => {
  it('shows the stored signature, and saves the edited one', () => {
    let saved = null;
    const modal = openSignatureDialog({ value: 'Ana', onSave: (text) => { saved = text; } });
    const input = modal.panel.querySelector('#signature-text');
    expect(input.value).toBe('Ana');
    expect(modal.panel.querySelector('.signature-preview').textContent).toBe('-- \nAna');

    input.value = 'Ana\nPuter  \n';
    input.dispatchEvent(new Event('input'));
    expect(modal.panel.querySelector('.signature-preview').textContent).toBe('-- \nAna\nPuter');
    modal.panel.querySelector('.signature-form')
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

    expect(saved).toBe('Ana\nPuter');
    expect(document.querySelector('.modal-root')).toBe(null);
  });

  it('saves nothing when cancelled, or when nothing changed', () => {
    let saves = 0;
    const cancelled = openSignatureDialog({ value: 'Ana', onSave: () => { saves++; } });
    cancelled.panel.querySelector('.btn:not(.btn-primary)').click();
    expect(document.querySelector('.modal-root')).toBe(null);

    const unchanged = openSignatureDialog({ value: 'Ana', onSave: () => { saves++; } });
    unchanged.panel.querySelector('.signature-form')
      .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    expect(saves).toBe(0);
  });

  it('saves an emptied signature as removal', () => {
    let saved = 'unset';
    const modal = openSignatureDialog({ value: 'Ana', onSave: (text) => { saved = text; } });
    const input = modal.panel.querySelector('#signature-text');
    input.value = '';
    input.dispatchEvent(new Event('input'));
    expect(modal.panel.querySelector('.signature-preview').hidden).toBe(true);
    modal.panel.querySelector('.btn-primary').click();
    expect(saved).toBe('');
  });
});
