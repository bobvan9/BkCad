import { describe, it, expect } from 'vitest';
import { adaptHtmlForDark, stripUnpaintedDarkInk } from '../src/lib/darkmail.js';

/**
 * HTML mail is written for a white page. The dark workspace maps it onto the
 * dark canvas without repainting what the sender actually designed: neutral
 * white surfaces become the dark surface, dark ink turns light, and anything
 * with a real colour or an image keeps its colours.
 */

const adapt = (html) => {
  const box = document.createElement('div');
  box.innerHTML = adaptHtmlForDark(html);
  return box;
};

describe('adapting HTML mail for the dark canvas', () => {
  it('leaves uncoloured markup as it is', () => {
    const box = adapt('<p>Hi Bob</p><div><br></div>');
    expect(box.innerHTML).toBe('<p>Hi Bob</p><div><br></div>');
  });

  it('lightens dark ink in inline styles, attributes and font tags', () => {
    const box = adapt([
      '<p style="color:#000">one</p>',
      '<p style="color: rgb(0, 0, 0)">two</p>',
      '<font color="#000080">three</font>',
    ].join(''));
    const [one, two] = box.querySelectorAll('p');
    expect(one.style.color).not.toBe('#000');
    expect(one.style.color).not.toBe('rgb(0, 0, 0)');
    expect(two.style.color).not.toBe('rgb(0, 0, 0)');
    expect(box.querySelector('font').getAttribute('color')).not.toBe('#000080');
  });

  it('keeps the hue of dark coloured ink while making it readable', () => {
    const box = adapt('<p style="color:#0b2a6b">blue heading</p>');
    const color = box.querySelector('p').style.color;
    const hex = color.replace('#', '');
    const rgb = [0, 2, 4].map((i) => Number.parseInt(hex.slice(i, i + 2), 16));
    // Still clearly blue: blue is the dominant channel.
    expect(rgb[2]).toBeGreaterThan(rgb[0]);
    expect(rgb[2]).toBeGreaterThan(rgb[1]);
    expect(rgb[0] + rgb[1] + rgb[2]).toBeGreaterThan(300);
  });

  it('maps white and off-white neutral backgrounds to the dark surface', () => {
    const box = adapt([
      '<table bgcolor="#ffffff"><tr><td>cell</td></tr></table>',
      '<div style="background-color: #fff">block</div>',
      '<div style="background: #f4f4f2 no-repeat center">shorthand</div>',
    ].join(''));
    expect(box.querySelector('table').getAttribute('bgcolor')).toBe('#1e1f20');
    expect(box.querySelectorAll('div')[0].style.backgroundColor).toBe('#1e1f20');
    const shorthand = box.querySelectorAll('div')[1].getAttribute('style');
    expect(shorthand).toContain('#1e1f20');
    expect(shorthand).toContain('no-repeat center');
  });

  it('keeps a coloured background and the text drawn on it', () => {
    const box = adapt(
      '<div style="background:#ffeb3b;color:#000"><p>black on yellow</p></div>',
    );
    const div = box.querySelector('div');
    expect(div.style.backgroundColor).toBe('#ffeb3b');
    expect(div.style.color).toBe('#000');
    expect(box.querySelector('p').style.color).toBe('');
  });

  it('keeps a bgcolor design and its text colour', () => {
    const box = adapt(
      '<table bgcolor="#0b57d0"><tr><td><span style="color:#ffffff">white on blue</span></td></tr></table>',
    );
    expect(box.querySelector('table').getAttribute('bgcolor')).toBe('#0b57d0');
    expect(box.querySelector('span').getAttribute('style')).toContain('#ffffff');
  });

  it('leaves image and gradient backgrounds alone, with their text', () => {
    const box = adapt([
      '<div style="background:url(https://example.com/bg.png) no-repeat;color:#000">a</div>',
      '<div style="background-image:linear-gradient(#fff, #eee);color:#222">b</div>',
      '<div style="background:linear-gradient(#000, #333)"><p style="color:#fff">c</p></div>',
    ].join(''));
    const [a, b] = box.querySelectorAll('div');
    expect(a.style.background).toContain('example.com/bg.png');
    expect(a.style.background).toContain('no-repeat');
    expect(a.style.color).toBe('#000');
    expect(b.style.backgroundImage).toContain('linear-gradient');
    expect(b.style.color).toBe('#222');
  });

  it('resets the canvas for a white block inside a coloured one', () => {
    const box = adapt(
      '<div style="background:#0b57d0;color:#000">'
      + '<div style="background:#ffffff;color:#000">inner</div>'
      + '</div>',
    );
    const [outer, inner] = box.querySelectorAll('div');
    expect(outer.style.color).toBe('#000');
    expect(inner.style.backgroundColor).toBe('#1e1f20');
    expect(inner.style.color).not.toBe('#000');
  });

  it('adapts style sheets without touching unrelated properties', () => {
    const box = adapt(
      '<style>.wrap{color:#222;background-color:#fff;border-color:#000}.muted{color:#777}</style><p>hi</p>',
    );
    const css = box.querySelector('style').textContent;
    expect(css).toContain('background-color:#1e1f20');
    expect(css).toContain('border-color:#000');
    expect(css).not.toContain('color:#222');
    expect(css).not.toContain('.muted{color:#777}');
  });

  it('keeps !important and alpha on adapted colours', () => {
    const box = adapt('<p style="color: rgba(0, 0, 0, 0.8) !important">faded</p>');
    const color = box.querySelector('p').style.color;
    expect(color).not.toContain('0, 0, 0');
    expect(box.querySelector('p').getAttribute('style')).toContain('!important');
    expect(color).toContain('0.8');
  });

  it('leaves light ink and light coloured fills untouched', () => {
    const box = adapt(
      '<p style="color:#ffffff">white text</p><div style="background:#ffeb3b">yellow</div>',
    );
    expect(box.querySelector('p').getAttribute('style')).toContain('#ffffff');
    expect(box.querySelector('div').style.backgroundColor).toBe('#ffeb3b');
  });
});

describe('preparing quoted mail for the composer', () => {
  const strip = (html) => {
    const box = document.createElement('div');
    box.innerHTML = stripUnpaintedDarkInk(html);
    return box;
  };

  it('drops dark ink when nothing was painted under it', () => {
    const box = strip(
      '<div style="color: #000000; font-size: 18px; font-family: verdana">'
      + '<div style="font-family: verdana; color: rgb(0, 0, 0);">Hi Bob</div>'
      + '<blockquote style="color: #000000; font-size: 14px">customer reply</blockquote>'
      + '</div>',
    );
    const outer = box.children[0];
    expect(outer.getAttribute('style')).toBe('font-size: 18px; font-family: verdana');
    expect(outer.querySelector('div').getAttribute('style')).toBe('font-family: verdana');
    expect(outer.querySelector('blockquote').getAttribute('style')).toBe('font-size: 14px');
    expect(box.textContent).toContain('Hi Bob');
  });

  it('keeps sender ink and background on painted blocks', () => {
    const box = strip('<div style="background-color: #ffeb3b; color: #000">black on yellow</div>');
    const div = box.children[0];
    expect(div.style.backgroundColor).toBe('#ffeb3b');
    expect(div.style.color).toBe('#000');
  });

  it('moves inherited dark ink onto a painted descendant before dropping it above', () => {
    const box = strip(
      '<div style="color: #000"><span style="background-color: #ffeb3b">callout</span></div>',
    );
    const outer = box.children[0];
    expect(outer.getAttribute('style')).toBeNull();
    const span = outer.querySelector('span');
    expect(span.style.backgroundColor).toBe('#ffeb3b');
    expect(span.style.color).toBe('#000');
  });

  it('leaves light ink alone', () => {
    const box = strip('<p style="color: #e8eaed">light text</p>');
    expect(box.querySelector('p').style.color).toBe('#e8eaed');
  });
});
