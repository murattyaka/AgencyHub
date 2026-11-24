import { autoAllocate, automationSummaryLabel, calculateInvoice, formatAmount, invoiceStatusText, isInvoicePaid, missingLabel } from './finance-api';

describe('invoiceStatusText', () => {
  it('shows "Ödendi" only for fully collected issued sales invoices', () => {
    expect(isInvoicePaid({ kind: 'Sales', status: 'Issued', openAmount: 0 })).toBe(true);
    expect(invoiceStatusText({ kind: 'Sales', status: 'Issued', openAmount: 0 })).toBe('Ödendi');
    expect(isInvoicePaid({ kind: 'Sales', status: 'Issued', openAmount: 10 })).toBe(false);
    expect(isInvoicePaid({ kind: 'Return', status: 'Issued', openAmount: 0 })).toBe(false);
    expect(isInvoicePaid({ kind: 'Sales', status: 'Draft', openAmount: 0 })).toBe(false);
    expect(invoiceStatusText({ kind: 'Sales', status: 'Draft', openAmount: 0 })).toBe('Taslak');
  });
});

describe('calculateInvoice', () => {
  it('uses the server rules (same numbers as the backend unit test)', () => {
    const totals = calculateInvoice(
      [
        { productId: null, description: 'A', quantity: 3, unit: 'Hour', unitPrice: 333.33, discountPercent: null, vatRate: 20 },
        { productId: null, description: 'B', quantity: 1, unit: 'Hour', unitPrice: 100, discountPercent: 50, vatRate: 10 },
      ],
      10,
    );

    expect(totals.subtotal).toBe(1049.99);
    expect(totals.discountTotal).toBe(105);
    expect(totals.netTotal).toBe(944.99);
    expect(totals.vatTotal).toBe(184.5);
    expect(totals.grandTotal).toBe(1129.49);
  });
});

describe('autoAllocate', () => {
  const open = [
    { id: 'late', dueDate: '2026-12-01', openAmount: 500 },
    { id: 'early', dueDate: '2026-10-01', openAmount: 300.1 },
  ];

  it('settles the oldest due date first and stops at the amount', () => {
    expect(autoAllocate(400, open)).toEqual([
      { documentId: 'early', amount: 300.1 },
      { documentId: 'late', amount: 99.9 },
    ]);
  });

  it('never allocates more than is open', () => {
    expect(autoAllocate(10_000, open).reduce((s, a) => s + a.amount, 0)).toBeCloseTo(800.1, 2);
    expect(autoAllocate(0, open)).toEqual([]);
  });
});

describe('missingLabel', () => {
  it('translates known server items and keeps unknown ones', () => {
    expect(missingLabel('integrator credentials')).toBe('entegratör kullanıcı adı ve şifresi');
    expect(missingLabel('something new')).toBe('something new');
  });
});

describe('automationSummaryLabel', () => {
  it('translates the server summary', () => {
    expect(automationSummaryLabel('subscriptions: 1 drafts, 2 issued, 0 errors; reminders: 3 sent, 0 failed; digest: sent; CRM tasks: 4')).toBe(
      'Abonelikler: 1 taslak, 2 kesildi, 0 hata; hatırlatmalar: 3 gönderildi, 0 başarısız; ekip özeti: gönderildi; CRM görevleri: 4',
    );
    expect(automationSummaryLabel(null)).toBe('—');
  });
});

describe('formatAmount', () => {
  it('shows kuruş', () => {
    expect(formatAmount(1234.5, 'TRY')).toContain('1.234,50');
  });
});
