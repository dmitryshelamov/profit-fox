import {
  amountIn,
  changeText,
  changeTone,
  buyShareText,
  buyShareTone,
  clockText,
  coinOf,
  countText,
  fundingSumText,
  liquidationText,
  momentText,
  netBuysText,
  pointsText,
  pointsTone,
  priceIn,
  pumpAgeText,
  pumpBadgeText,
  pumpSinceText,
  signTone,
  sizeText,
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

// Change add-pair-window-stats, task 4.2: the words of the table of windows of a pair.
describe('the words of the windows of a pair', () => {
  it('writes a count of coins in thousands, millions and billions with three digits', () => {
    expect(countText(756_000)).toBe('756 тыс');
    expect(countText(2_620_000)).toBe('2.62 млн');
    expect(countText(10_900_000)).toBe('10.9 млн');
    expect(countText(132_000_000)).toBe('132 млн');
    expect(countText(1_520)).toBe('1.52 тыс');
    expect(countText(42.5)).toBe('42.5');
    expect(countText(3.25e9)).toBe('3.25 млрд');
    expect(countText(0)).toBe('0');
    expect(countText(null)).toBe('—');
  });

  // Task 7.4: the scale is taken after the rounding, so a count just under a step reads in the next one.
  it('moves a count rounded up to a thousand of its scale into the next scale', () => {
    expect(countText(999_600)).toBe('1.00 млн');
    expect(countText(999_400)).toBe('999 тыс');
    expect(countText(99_996)).toBe('100 тыс');
    expect(countText(9_999.6)).toBe('10.0 тыс');
    expect(countText(999.996)).toBe('1.00 тыс');
    expect(countText(999_999_999)).toBe('1.00 млрд');
  });

  it('writes the share of buys in whole percent, green above half and red below', () => {
    expect(buyShareText(0.58)).toBe('58 %');
    expect(buyShareText(null)).toBe('—');
    expect(buyShareTone(0.58)).toBe('text-ok');
    expect(buyShareTone(0.49)).toBe('text-err');
    expect(buyShareTone(0.5)).toBe('text-text');
    expect(buyShareTone(0.4994)).toBe('text-text');
    expect(buyShareTone(null)).toBe('text-text');
  });

  it('writes the funding paid with its sign and four digits, and a window without payments as 0', () => {
    expect(fundingSumText(0.000412)).toBe('+0.0412 %');
    expect(fundingSumText(-0.00004)).toBe('-0.0040 %');
    expect(fundingSumText(0)).toBe('0');
    expect(fundingSumText(null)).toBe('—');
  });

  // Task 7.4: a sum that rounds to 0.0000 % is written as no payment.
  it('writes a funding sum rounding to zero as 0', () => {
    expect(fundingSumText(0.0000001)).toBe('0');
    expect(fundingSumText(-0.0000004)).toBe('0');
    expect(fundingSumText(0.0000006)).toBe('+0.0001 %');
  });

  it('takes the coin of a pair from its symbol', () => {
    expect(coinOf('SOLUSDT')).toBe('SOL');
    expect(coinOf('1000PEPEUSDT')).toBe('1000PEPE');
  });
});

// Change redesign-pair-page, review of group 4: the net buys of a pair with a small turnover are not «0».
describe('the net buys of a window', () => {
  it('writes the net buys under a million in thousands, as the amounts', () => {
    expect(netBuysText(17_000)).toBe('+17 тыс');
    expect(netBuysText(-17_400)).toBe('-17 тыс');
  });

  it('writes the net buys from a tenth of a million in millions', () => {
    expect(netBuysText(-800_000)).toBe('-0.8 млн');
    expect(netBuysText(28_800_000)).toBe('+28.8 млн');
    expect(netBuysText(124_000_000)).toBe('+124 млн');
  });

  it('writes the net buys under a thousand as they are, and an even zero as 0', () => {
    expect(netBuysText(400)).toBe('+400');
    expect(netBuysText(0)).toBe('0');
    expect(netBuysText(null)).toBe('—');
  });

  it('gives an even zero no colour', () => {
    expect(signTone(0)).toBe('text-text');
    expect(signTone(400)).toBe('text-ok');
  });
});

// Change redesign-pair-page, review of group 5: the unit of an amount is chosen after it is rounded — an amount that rounds
// up to a thousand of one unit is written in the next one.
describe('the units of an amount at their edges', () => {
  it('writes the liquidations in the unit their rounded amount has', () => {
    expect(liquidationText(999)).toBe('999');
    expect(liquidationText(999.6)).toBe('1 тыс');
    expect(liquidationText(999_499)).toBe('999 тыс');
    expect(liquidationText(999_999)).toBe('1.0 млн');
    expect(liquidationText(999_940_000)).toBe('999.9 млн');
    expect(liquidationText(999_960_000)).toBe('1.00 млрд');
    expect(liquidationText(10_000_000)).toBe('10.0 млн');
    expect(liquidationText(0)).toBe('0');
  });

  it('writes an amount in the unit its rounded value has', () => {
    expect(sizeText(999.6)).toBe('1 тыс');
    expect(sizeText(999_999)).toBe('1 млн');
    expect(sizeText(999_600_000)).toBe('1 млрд');
    expect(sizeText(999_499)).toBe('999 тыс');
    expect(sizeText(4_784_000, 2)).toBe('4.78 млн');
    expect(sizeText(999_996_000, 2)).toBe('1 млрд');
    expect(sizeText(999_994_000, 2)).toBe('999.99 млн');
  });

  it('writes the net buys in the unit their rounded value has', () => {
    expect(netBuysText(99_960)).toBe('+0.1 млн');
    expect(netBuysText(99_499)).toBe('+99 тыс');
    expect(netBuysText(-999_960_000)).toBe('-1.00 млрд');
    expect(netBuysText(999_400_000)).toBe('+999 млн');
  });
});

// Review of the stand: a change that rounds to zero is written without a sign and gets no colour.
describe('a change that rounds to zero', () => {
  it('has no sign', () => {
    expect(changeText(0.00001)).toBe('0.00 %');
    expect(changeText(-0.00001)).toBe('0.00 %');
    expect(changeText(-0.0004, 1)).toBe('0.0 %');
    expect(changeText(-0.0006, 1)).toBe('-0.1 %');
    expect(pointsText(-0.0004)).toBe('0.0 п.п.');
    expect(pointsText(0.0004)).toBe('0.0 п.п.');
    expect(pointsText(-0.002)).toBe('-0.2 п.п.');
  });

  it('has no colour', () => {
    expect(changeTone(-0.00001)).toBe('text-text');
    expect(changeTone(-0.0004, 1)).toBe('text-text');
    expect(changeTone(-0.0006, 1)).toBe('text-err');
    expect(pointsTone(0.0004)).toBe('text-text');
    expect(pointsTone(0.002)).toBe('text-ok');
  });
});
