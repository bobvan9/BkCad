import { describe, expect, it } from 'vitest';
import { measureLabel, realLength } from '../src/core/measure.js';

describe('measuring on the page', () => {
  it('measures in millimetres by default', () => {
    expect(realLength(72)).toBeCloseTo(25.4);
    expect(measureLabel('distance', [{ x: 0, y: 0 }, { x: 72, y: 0 }], { unit: 'mm', ratio: 1 })).toBe(
      '25.40 mm',
    );
  });

  it('converts the chosen unit and drawing scale', () => {
    expect(realLength(72, { unit: 'in' })).toBeCloseTo(1);
    expect(realLength(72, { unit: 'cm', ratio: 2 })).toBeCloseTo(5.08);
    expect(
      measureLabel(
        'area',
        [
          { x: 0, y: 0 },
          { x: 72, y: 0 },
          { x: 72, y: 72 },
          { x: 0, y: 72 },
        ],
        { unit: 'cm', ratio: 1 },
      ),
    ).toBe('6.45 sq cm');
  });
});
