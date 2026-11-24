import { PRODUCT_NAME, pageTitle } from './brand';

describe('brand', () => {
  it('uses Yaka Yazılım as the visible product name', () => {
    expect(PRODUCT_NAME).toBe('Yaka Yazılım');
  });

  it('builds page titles with the product name', () => {
    expect(pageTitle('Faturalar')).toBe('Faturalar · Yaka Yazılım');
  });
});
