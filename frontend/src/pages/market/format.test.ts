import {
  amountIn,
  clockText,
  momentText,
  priceIn,
  pumpAgeText,
  pumpBadgeText,
  pumpSinceText,
} from './format';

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

// Change add-pump-events, task 6.1: spec pump-events «Колонка „Памп“ в „Рынке“».
describe('the words of an event of the pump', () => {
  it('writes its age as «сейчас» under a minute, in minutes under an hour and in whole hours after', () => {
    expect(pumpAgeText(40_000)).toBe('сейчас');
    expect(pumpAgeText(12 * 60_000 + 30_000)).toBe('12 мин');
    expect(pumpAgeText(59 * 60_000)).toBe('59 мин');
    expect(pumpAgeText((3 * 60 + 20) * 60_000)).toBe('3 ч');
    expect(pumpAgeText(-5_000)).toBe('сейчас');
  });

  it('writes the badge with the rise in whole percent and the age', () => {
    expect(pumpBadgeText(0.34, 12 * 60_000)).toBe('🚀 +34 % · 12 мин');
    expect(pumpBadgeText(0.3149, 40_000)).toBe('🚀 +31 % · сейчас');
  });

  it('writes the change of the price since the event with a comma', () => {
    expect(pumpSinceText(0.00402, 0.0045)).toBe('с тех пор +11,9 %');
    expect(pumpSinceText(3.0412, 2.9)).toBe('с тех пор -4,6 %');
    expect(pumpSinceText(0.00402, null)).toBe('');
  });
});
