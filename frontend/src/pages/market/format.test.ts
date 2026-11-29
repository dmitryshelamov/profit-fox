import { amountIn, clockText, momentText, priceIn } from './format';

// Change fix-pair-chart-and-local-time, tasks 3.2 and 3.3: the moments of the market in the zone of the browser
// (Europe/Moscow in the tests), without «UTC».
describe('the moments of the market', () => {
  it('writes them in the zone of the browser', () => {
    expect(momentText(Date.UTC(2026, 10, 22, 14, 30))).toBe('22.11 17:30');
    expect(clockText(Date.UTC(2026, 10, 22, 14, 32, 5))).toBe('17:32:05');
    expect(momentText(null)).toBe('—');
    expect(clockText(undefined)).toBe('—');
  });
});

// Change add-moex-shares, task 9.2: a share of MOEX in roubles, a pair as before.
describe('the amounts in their currency', () => {
  it('writes roubles with their sign and USDT without one', () => {
    expect(priceIn(301.5, 'RUB')).toBe('301.50 ₽');
    expect(priceIn(238.42, 'USDT')).toBe('238.42');
    expect(amountIn(12.4e9, 'RUB')).toBe('12.4 млрд ₽');
    expect(amountIn(842e6, 'USDT')).toBe('842 млн');
    expect(amountIn(null, 'RUB')).toBe('—');
  });
});
