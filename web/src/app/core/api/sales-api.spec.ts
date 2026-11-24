import { QuoteLineInput, calculateQuote, roundMoney } from './sales-api';

function line(partial: Partial<QuoteLineInput>): QuoteLineInput {
  return {
    productId: null,
    description: 'Kalem',
    quantity: 1,
    unit: 'Piece',
    unitPrice: 0,
    discountPercent: null,
    vatRate: 20,
    recurrence: 'None',
    ...partial,
  };
}

describe('roundMoney', () => {
  it('rounds half away from zero like the server', () => {
    expect(roundMoney(10.005)).toBe(10.01);
    expect(roundMoney(1.005)).toBe(1.01);
    expect(roundMoney(2.002)).toBe(2);
    expect(roundMoney(-1.005)).toBe(-1.01);
  });
});

describe('calculateQuote', () => {
  it('matches the server calculation (line discount, general discount, VAT per line)', () => {
    const totals = calculateQuote([line({ quantity: 2, unitPrice: 1000, discountPercent: 10 }), line({ quantity: 3, unitPrice: 333.33, vatRate: 10 })], 5);

    expect(totals.subtotal).toBe(2799.99);
    expect(totals.discountTotal).toBe(140);
    expect(totals.vatTotal).toBe(437);
    expect(totals.netTotal).toBe(2659.99);
    expect(totals.grandTotal).toBe(3096.99);
    expect(totals.vat).toEqual([
      { rate: 10, base: 949.99, vat: 95 },
      { rate: 20, base: 1710, vat: 342 },
    ]);
  });

  it('sums recurring lines per period', () => {
    const totals = calculateQuote(
      [line({ unitPrice: 40000 }), line({ unitPrice: 2500, recurrence: 'Monthly' }), line({ unitPrice: 1200, recurrence: 'Yearly' })],
      0,
    );
    expect(totals.recurringMonthly).toBe(2500);
    expect(totals.recurringYearly).toBe(1200);
    expect(totals.grandTotal).toBe(52440);
  });
});
