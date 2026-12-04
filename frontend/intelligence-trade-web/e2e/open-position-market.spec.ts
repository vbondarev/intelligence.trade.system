import { expect, test, type Page, type WebSocketRoute } from '@playwright/test';
import { candleFixture, candlesFixture, marketFixture, positionFixture } from '../src/test/positionFixtures';
import { MAIN_ID, mockBusinessData, mockPositionPage } from './uiMock';

async function openMarket(page: Page, missingFunding = false, precision: 'legacy' | 'available' | 'pending' = 'legacy') {
  let hub: WebSocketRoute | undefined;
  let candlesAvailable = true;
  let precisionAvailable = precision === 'available';
  let marketReads = 0;
  await mockBusinessData(page);
  await mockPositionPage(page);
  await page.route('**/bff/auth/session', route => route.fulfill({
    json: { authenticated: true, user: { userId: 'market-test', subject: 'market-test' } },
  }));
  await page.route('**/bff/auth/session/timing', route => route.fulfill({
    json: { serverTimeUtc: '2026-12-02T15:00:00Z', expiresAtUtc: '2026-12-02T16:00:00Z' },
  }));
  await page.routeWebSocket('**/bff/hubs/v1/updates', socket => {
    socket.onMessage(message => {
      if (typeof message === 'string' && message.includes('"protocol":"json"')) {
        socket.send('{}\u001e');
        hub = socket;
      }
    });
  });
  const base = marketFixture();
  const market = marketFixture({
    positionId: 'btc', symbol: 'XRPUSDT',
    price: { ...base.price, lastPrice: .935 },
    h1: { ...base.h1, support1: .924, support2: null, resistance1: .943, resistance2: .944, trendStrength: .82 },
    h4: { ...base.h4, support1: .915, support2: .91, resistance1: .946, resistance2: .947 },
    ...(precision !== 'legacy' && {
      instrumentPriceDecimals: 4,
      lastPriceText: '0.935',
      d1: { ...base.d1, support1: null, support2: null, resistance1: null, resistance2: null, volumeRatio: 2.7 },
    }),
  });
  await page.route('**/bff/me/positions/btc/market', route => {
    marketReads += 1;
    if (missingFunding) return route.fulfill({ status: 503 });
    const pending = precision === 'pending' && !precisionAvailable;
    return route.fulfill({ json: {
      ...market,
      ...(pending && { instrumentPriceDecimals: undefined, instrumentPricePrecisionPending: true }),
      derivatives: { ...market.derivatives, fundingRate: 0 },
    } });
  });
  await page.route('**/bff/me/positions/btc', route => route.fulfill({
    json: positionFixture({
      id: 'btc', exchangeAccountId: MAIN_ID, symbol: 'XRPUSDT', side: 'short', liquidationPrice: 139.78232036,
      averageEntryPrice: 0.935, breakEvenPrice: .936,
      ...(precision !== 'legacy' && { legendPrices: { entry: '0.935123456789012345', entrySource: 'positionAverage' } }),
    }),
  }));
  await page.route('**/bff/me/positions/btc/candles?*', route => {
    const interval = new URL(route.request().url()).searchParams.get('interval') ?? '1h';
    const minutes = { '15m': 15, '1h': 60, '4h': 240, '1d': 1440 }[interval] ?? 60;
    const samples = Array.from({ length: 80 }, (_, index) => {
      const time = new Date(Date.UTC(2026, 9, 12) - (79 - index) * minutes * 60_000).toISOString();
      const open = 0.935 + Math.sin(index / 4) * 0.004;
      return { ...candleFixture(time), open, high: open + .002, low: open - .001, close: open + .001, volume: (index + 1) * minutes };
    });
    const items = !candlesAvailable || (missingFunding && interval === '4h') ? [] : samples;
    return route.fulfill({ json: { ...candlesFixture(interval, items), symbol: 'XRPUSDT' } });
  });
  await page.goto(`/app?account=${MAIN_ID}`);
  await page.getByRole('link', { name: /^BTCUSDT/ }).click();
  await page.getByRole('tab', { name: 'Рынок' }).click();
  return {
    market: page.getByRole('tabpanel', { name: 'Рынок' }),
    getMarketReads: () => marketReads,
    makePrecisionAvailable: () => { precisionAvailable = true; },
    async refreshCandles(available: boolean) {
      await expect.poll(() => hub !== undefined).toBe(true);
      candlesAvailable = available;
      hub?.send(JSON.stringify({ type: 1, target: 'bff.realtime.ready', arguments: [] }) + '\u001e');
    },
  };
}

test('легенда выравнивает цены в обеих группах и сохраняет дробные цифры Bybit', async ({ page }) => {
  const { market } = await openMarket(page, false, 'available');
  const legend = market.getByRole('group', { name: 'Ценовые уровни' });
  const groups = legend.locator('.open-position-chart-legend-groups > section');
  await expect(groups).toHaveCount(2);
  await expect(legend).toContainText('0,935123456789012345');
  await expect(legend).toContainText('0,9350');

  // Измеряем ширину контейнера независимо от viewport и бокового списка.
  await legend.evaluate(element => { element.style.width = '640px'; });
  const wide = await groups.evaluateAll(items => items.map(item => {
    const bounds = item.getBoundingClientRect();
    const style = getComputedStyle(item);
    const rows = [...item.querySelectorAll('li')].map(row => ({
      edge: row.querySelector('.open-position-legend-price')!.getBoundingClientRect().right,
      stroke: row.querySelector('.open-position-legend-line')!.getBoundingClientRect().left,
      name: row.querySelector('.open-position-legend-line')!.nextElementSibling!.getBoundingClientRect().left,
    }));
    return {
      top: bounds.top, width: bounds.width, right: bounds.right,
      border: [style.borderTopWidth, style.borderRightWidth, style.borderBottomWidth, style.borderLeftWidth],
      rows,
    };
  }));
  expect(wide[0]!.top).toBeCloseTo(wide[1]!.top);
  expect(wide[0]!.width / wide[1]!.width).toBeCloseTo(1.5, 2);
  for (const group of wide) {
    expect(group.border).toEqual(['0px', '0px', '0px', '0px']);
    for (const row of group.rows) {
      expect(Math.abs(row.edge - group.right)).toBeLessThanOrEqual(1);
      expect(row.stroke).toBeLessThan(row.name);
    }
  }

  await legend.evaluate(element => { element.style.width = '300px'; });
  const top = (await groups.first().boundingBox())!;
  const bottom = (await groups.last().boundingBox())!;
  expect(top.x).toBeCloseTo(bottom.x);
  expect(top.width).toBeCloseTo(bottom.width);
  expect(bottom.y).toBeGreaterThanOrEqual(top.y + top.height);
});

test('тихая карточка показывает график при холодном кеше и сама получает точность', async ({ page }) => {
  const { market, getMarketReads, makePrecisionAvailable } = await openMarket(page, false, 'pending');
  const legend = market.getByRole('group', { name: 'Ценовые уровни' });
  const lastPrice = legend.getByText('Последняя цена', { exact: true }).locator('..');
  await expect(lastPrice).toContainText(/0,935\s/);
  await expect(market.getByRole('button', { name: 'Действия графика' })).toBeEnabled();
  const readsBeforeFollowUp = getMarketReads();
  makePrecisionAvailable();

  await expect(lastPrice).toContainText('0,9350', { timeout: 14_000 });
  expect(getMarketReads()).toBe(readsBeforeFollowUp + 1);
});

test('карты трендов сохраняют пороги сетки и подписывают шкалы по фактическому диапазону', async ({ page }) => {
  const { market } = await openMarket(page, false, 'available');
  await market.getByText('Тренды и индикаторы', { exact: true }).click();
  const trends = market.locator('.open-position-trends');
  const cards = trends.locator('.timeframe-card');
  const card = cards.filter({ has: page.getByRole('heading', { name: '1h', exact: true }) });
  await expect(card).toHaveCount(1);
  const strength = card.getByText('82/100', { exact: true });
  await expect(strength).toBeVisible();
  const strengthScale = card.locator('.open-position-indicator-scale').first();
  const fill = strengthScale.locator('.open-position-scale-fill');
  expect((await fill.boundingBox())!.width / (await strengthScale.boundingBox())!.width).toBeCloseTo(.82, 2);
  expect((await strengthScale.boundingBox())!.y).toBeGreaterThan((await strength.boundingBox())!.y);

  const rsi = card.locator('.open-position-trend-row').filter({ hasText: 'RSI (14)' });
  await expect(rsi.locator('.open-position-scale-labels > span')).toHaveText(['0', '30', '70', '100']);
  const volume = card.locator('.open-position-trend-row').filter({ hasText: 'Относительный объём' });
  await expect(volume.locator('.open-position-scale-labels > span')).toHaveText(['0×', '1,00×', '3,00×']);
  const atr = card.locator('.open-position-trend-row').filter({ hasText: 'ATR (14)' });
  await expect(atr.locator('.open-position-atr-absolute')).toContainText('USDT');
  expect((await atr.locator('dd').boundingBox())!.x).toBeGreaterThan((await atr.locator('dt').boundingBox())!.x);

  for (const [width, columns] of [['26.9rem', 1], ['27rem', 2], ['51.9rem', 2], ['52rem', 4]] as const) {
    await trends.evaluate((element, value) => { element.style.width = value; }, width);
    await expect.poll(() => cards.evaluateAll(items => {
      const tops = items.map(item => item.getBoundingClientRect().top);
      return tops.filter(top => Math.abs(top - tops[0]!) < 1).length;
    })).toBe(columns);
  }

  const heights = await cards.evaluateAll(items => items.map(item => item.getBoundingClientRect().height));
  expect(Math.max(...heights) - Math.min(...heights)).toBeGreaterThan(10);
  const axis = card.locator('.open-position-level-axis');
  await expect(axis).toBeVisible();
  const value = card.locator('.open-position-level-value').first();
  const name = card.locator('.open-position-level-name').first();
  const axisX = (await axis.boundingBox())!.x;
  const valueRect = (await value.boundingBox())!;
  expect(valueRect.x + valueRect.width).toBeLessThan(axisX);
  expect((await name.boundingBox())!.x).toBeGreaterThan(axisX);
});

test('рыночные уровни переключаются вместе с интервалом, снимок и безубыток сохраняются', async ({ page }) => {
  const { market } = await openMarket(page);
  const legend = market.getByRole('group', { name: 'Ценовые уровни' });
  await expect(legend.getByText('Безубыток', { exact: true }).locator('..')).toContainText('0,936');
  await expect(legend.getByText('Поддержка', { exact: true }).locator('..')).toContainText('0,924');
  await expect(legend.getByText('Сопротивление', { exact: true }).locator('..')).toContainText('0,943');
  const timestamp = market.locator('.chart-header .open-position-chart-caption time');
  await expect(timestamp).toHaveAttribute('datetime', '2026-10-12T09:05:00Z');
  await market.getByRole('button', { name: '4 ч', exact: true }).click();
  await expect(legend.getByText('Поддержка', { exact: true }).locator('..')).toContainText('0,915');
  await expect(legend.getByText('Сопротивление', { exact: true }).locator('..')).toContainText('0,946');
  await expect(legend.getByText('Безубыток', { exact: true }).locator('..')).toContainText('0,936');
  await expect(timestamp).toHaveAttribute('datetime', '2026-10-12T09:05:00Z');
});

test('поздний ответ свечей старого интервала не снимает загрузку нового и не подменяет его данные', async ({ page }) => {
  await page.addInitScript(() => {
    const realFetch = window.fetch.bind(window);
    window.fetch = (input, init) => {
      const url = new URL(input instanceof Request ? input.url : String(input), location.href);
      // На одном интервале транспорт отвечает даже после отмены, чтобы проверить защиту от старой выборки.
      const delayed = url.pathname.endsWith('/candles') && url.searchParams.get('interval') === '15m';
      return realFetch(input, delayed ? { ...init, signal: null } : init);
    };
  });
  const { market } = await openMarket(page);
  const menu = market.getByRole('button', { name: 'Действия графика' });
  await expect(menu).toBeEnabled();
  let releaseOld!: () => void;
  let releaseCurrent!: () => void;
  const old = new Promise<void>((resolve) => { releaseOld = resolve; });
  const current = new Promise<void>((resolve) => { releaseCurrent = resolve; });
  const requested: string[] = [];
  await page.route('**/bff/me/positions/btc/candles?*', async (route) => {
    const interval = new URL(route.request().url()).searchParams.get('interval');
    if (interval !== '15m' && interval !== '4h') return route.fallback();
    requested.push(interval);
    await (interval === '15m' ? old : current);
    const items = interval === '4h' ? [] : [candleFixture('2026-10-12T08:00:00Z', 100_000)];
    await route.fulfill({ json: { ...candlesFixture(interval, items), symbol: 'XRPUSDT' } });
  });
  try {
    await market.getByRole('button', { name: '15 мин', exact: true }).click();
    await expect.poll(() => requested).toEqual(['15m']);
    await market.getByRole('button', { name: '4 ч', exact: true }).click();
    await expect.poll(() => requested).toEqual(['15m', '4h']);
    const late = page.waitForResponse((response) => response.url().includes('/candles?interval=15m'));
    releaseOld();
    expect(await (await late).finished()).toBeNull();
    await expect(market.getByText('Загружаем свечи…', { exact: true })).toBeVisible();
    await expect(menu).toBeDisabled();
    releaseCurrent();
    await expect(market.getByText('Свечей для интервала 4 ч нет.')).toBeVisible();
    await expect(menu).toBeDisabled();
    await expect(market.getByRole('button', { name: '4 ч', exact: true })).toHaveAttribute('aria-pressed', 'true');
  } finally {
    releaseOld();
    releaseCurrent();
  }
});

test('карта уровней разносит увеличенные подписи и сохраняет контур в forced-colors', async ({ page, browserName }) => {
  const { market } = await openMarket(page);
  await market.getByText('Тренды и индикаторы', { exact: true }).click();
  const trends = market.locator('.open-position-trends');
  const card = trends.getByRole('heading', { name: '1h', exact: true }).locator('..');
  await trends.evaluate((element) => { (element as HTMLElement).style.width = '320px'; });
  const typography = await page.addStyleTag({ content: '.open-position-level-label { font-size: 24px; }' });
  const labels = card.locator('.open-position-level-label');
  await expect(labels).toHaveCount(4);
  await expect(card.locator('.open-position-level-missing')).toContainText('Поддержка 2');
  await expect(card.locator('.open-position-level-plot .second.support')).toHaveCount(0);
  await expect.poll(() => labels.evaluateAll((items) => {
    const rects = items.map((item) => item.getBoundingClientRect());
    return Math.min(...rects.slice(1).map((rect, index) => rect.top - rects[index]!.bottom));
  })).toBeGreaterThanOrEqual(2.9);
  const marks = card.locator('.open-position-level-mark');
  const compactDistance = await marks.evaluateAll((items) => items[1]!.getBoundingClientRect().top - items[0]!.getBoundingClientRect().top);
  await expect(card.locator('.open-position-level-connector').first()).toBeAttached();
  await typography.evaluate((element) => element.parentNode?.removeChild(element));
  const normalDistance = await marks.evaluateAll((items) => items[1]!.getBoundingClientRect().top - items[0]!.getBoundingClientRect().top);
  expect(normalDistance).toBeCloseTo(compactDistance);
  const ax = await card.ariaSnapshot();
  for (const label of ['Сила тренда', 'RSI (14)', 'ATR (14)', 'Относительный объём']) expect(ax).toContain(label);
  expect(ax).not.toMatch(/text: (30|70|1,00×)/);
  if (browserName === 'chromium') {
    const marker = card.locator('.last .open-position-level-mark');
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ forcedColors: 'active', colorScheme });
      const colors = await marker.evaluate((element) => {
        const style = getComputedStyle(element);
        return { border: style.borderTopColor, background: style.backgroundColor, width: style.borderTopWidth };
      });
      expect(colors.width).toBe('2px');
      expect(colors.border).not.toBe(colors.background);
    }
  }
  await trends.evaluate((element) => { (element as HTMLElement).style.removeProperty('width'); });
});

test('первый Escape закрывает меню графика при видимой подсказке оценки', async ({ page, hasTouch }) => {
  test.skip(hasTouch, 'Наведение проверяется в настольном браузере');
  await page.setViewportSize({ width: 1440, height: 900 });
  const { market } = await openMarket(page);
  const menu = market.getByRole('button', { name: 'Действия графика' });
  await expect(menu).toBeEnabled();
  await menu.press('Enter');
  const item = market.getByRole('menuitem', { name: 'Показать все уровни' });
  await expect(market.getByRole('menu').locator('[data-autofocus]')).toBeFocused();
  await page.keyboard.press('ArrowDown');
  await expect(item).toBeFocused();

  await page.getByRole('button', { name: 'Оценить позицию' }).hover();
  const hint = page.getByRole('tooltip').filter({ hasText: 'Оценить позицию' });
  await expect(hint).toBeVisible();
  await expect(item).toBeVisible();
  await expect(item).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(hint).toBeHidden();
  await expect(item).toBeHidden();
  await expect(menu).toBeFocused();
});

test('данные XRP SHORT доступны на четырёх интервалах и сохраняются при развороте графика', async ({ page, browserName }) => {
  test.skip(browserName !== 'chromium', 'Проверка нативного полноэкранного режима выполняется в Chromium');
  const { market } = await openMarket(page);
  const turn = market.getByRole('button', { name: 'На весь экран', exact: true });
  await expect(market.getByText('Funding Rate', { exact: true })).toBeVisible();
  await expect(market.getByText('0,0000 %')).toBeVisible();
  const nextFunding = market.getByText(/Следующее начисление/);
  await expect(nextFunding).toBeVisible();
  const secondarySize = await nextFunding.evaluate(element => parseFloat(getComputedStyle(element).fontSize));
  const rateSize = await market.getByText('0,0000 %').evaluate(element => parseFloat(getComputedStyle(element).fontSize));
  expect(secondarySize).toBeLessThan(rateSize);
  await expect(market.getByText('Вид графика', { exact: true })).toHaveCount(0);
  await expect(market.getByText('Данные графика и ценовые уровни', { exact: true })).toHaveCount(0);
  await expect(market.getByRole('button', { name: 'Данные свечей' })).toHaveCount(0);
  await expect(market.getByRole('button', { name: 'Управление графиком' })).toHaveCount(0);
  await expect(market.locator('dialog')).toHaveCount(0);
  await expect(market.getByRole('table', { name: /Свечи|Ценовые уровни/ })).toHaveCount(0);
  const menu = market.getByRole('button', { name: 'Действия графика' });
  await expect(market.getByRole('button', { name: 'Показать все уровни' })).toHaveCount(0);
  for (const label of ['15 мин', '1 ч', '4 ч', '1 д']) {
    await market.getByRole('button', { name: label, exact: true }).click();
    await expect(market.getByRole('group', { name: `Свечной график XRPUSDT, интервал ${label}` })).toBeVisible();
    await expect(menu).toBeEnabled();
    await expect(market.locator('.open-position-chart-legend')).toContainText('139,78232036');
  }
  const chart = market.getByRole('group', { name: /^Свечной график XRPUSDT/ });
  await chart.focus();
  await expect(chart).toBeFocused();
  await chart.press('+');
  await chart.press('ArrowUp');
  await turn.click();
  const exit = market.getByRole('button', { name: 'Выйти из полного экрана' });
  await expect(exit).toBeFocused();
  await expect.poll(() => page.evaluate(() => Boolean(document.fullscreenElement))).toBe(true);
  await menu.press('Enter');
  const showAll = market.getByRole('menuitem', { name: 'Показать все уровни' });
  await expect(showAll).toBeVisible();
  await showAll.press('Enter');
  await menu.press('Enter');
  const back = market.getByRole('menuitem', { name: 'Вернуться к свечам' });
  await expect(back).toBeVisible();
  await back.press('Escape');
  await expect(menu).toBeFocused();
  await expect(exit).toBeVisible();
  await menu.press('Escape');
  await expect(turn).toBeFocused();
  await expect(market.getByRole('button', { name: '1 д', exact: true })).toHaveAttribute('aria-pressed', 'true');
  await turn.click();
  await expect(exit).toHaveAttribute('aria-pressed', 'true');
  await page.evaluate(() => document.exitFullscreen());
  await expect(turn).toBeFocused();

  await page.goto('/app/positions/btc');
  await page.getByText('Данные графика и ценовые уровни', { exact: true }).click();
  await expect(page.getByRole('table', { name: 'Свечи XRPUSDT, 1h, UTC' }).getByRole('row')).toHaveCount(81);
  await page.getByText('Вид графика', { exact: true }).click();
  await expect(page.getByRole('button', { name: 'Увеличить масштаб времени' })).toBeVisible();
});

test('при отказе fullscreen разворачивает график в приложении и различает пустые свечи и недоступный рынок', async ({ page }) => {
  await page.addInitScript(() => {
    HTMLElement.prototype.requestFullscreen = () => Promise.reject(new Error('Fullscreen unavailable'));
  });
  await page.setViewportSize({ width: 320, height: 740 });
  const { market } = await openMarket(page, true);
  await expect(market.getByText('Funding Rate', { exact: true }).locator('..')).toContainText('Нет данных');
  await market.getByRole('button', { name: '4 ч', exact: true }).click();
  await expect(market.getByText('Свечей для интервала 4 ч нет.')).toBeVisible();
  const turn = market.getByRole('button', { name: 'На весь экран', exact: true });
  await turn.click();
  const workspace = market.getByRole('dialog', { name: 'График позиции' });
  await expect(workspace).toHaveAttribute('data-chart-fullscreen', 'fallback');
  await expect(workspace.getByRole('region', { name: 'Рыночный контекст' })).toBeVisible();
  await expect(workspace.getByRole('region', { name: 'Рыночный контекст' }).getByRole('button', { name: 'Повторить' })).toBeVisible();
  await expect(workspace.getByText('Свечей для интервала 4 ч нет.')).toBeVisible();
  await expect(workspace.getByRole('button', { name: 'Действия графика' })).toBeDisabled();
  await expect(workspace.locator('dialog')).toHaveCount(0);
  await expect(workspace.getByRole('table', { name: /Свечи|Ценовые уровни/ })).toHaveCount(0);
  expect(await workspace.evaluate(element => element.getBoundingClientRect().width)).toBeLessThanOrEqual(320);
  await workspace.getByRole('button', { name: 'Выйти из полного экрана' }).click();
  await expect(turn).toBeFocused();
});

for (const mode of ['native', 'fallback'] as const) {
  test(`предупреждение о сессии закрывает разворот графика (${mode}) и позволяет продлить сессию`, async ({ page, browserName }) => {
    test.skip(mode === 'native' && browserName !== 'chromium', 'Нативный полноэкранный режим проверяется в Chromium');
    if (mode === 'fallback') {
      await page.addInitScript(() => {
        HTMLElement.prototype.requestFullscreen = () => Promise.reject(new Error('Fullscreen unavailable'));
      });
    }
    const { market } = await openMarket(page);
    const turn = market.getByRole('button', { name: 'На весь экран', exact: true });
    await turn.click();
    await expect(market.getByRole('dialog', { name: 'График позиции' })).toHaveAttribute('data-chart-fullscreen', mode);
    if (mode === 'native') {
      await expect.poll(() => page.evaluate(() => Boolean(document.fullscreenElement))).toBe(true);
    }

    await page.route('**/bff/auth/session/timing', route => route.fulfill({
      json: { serverTimeUtc: '2026-12-02T15:00:00Z', expiresAtUtc: '2026-12-02T15:01:55Z' },
    }));
    await page.route('**/bff/auth/antiforgery', route => route.fulfill({ json: { requestToken: 'market-test-token' } }));
    await page.route('**/bff/auth/session/extend', route => route.fulfill({
      json: { serverTimeUtc: '2026-12-02T15:00:00Z', expiresAtUtc: '2026-12-02T16:00:00Z' },
    }));
    await page.evaluate(() => window.dispatchEvent(new Event('focus')));

    const warning = page.getByRole('dialog', { name: 'Сессия скоро завершится' });
    const extend = warning.getByRole('button', { name: 'Продлить сессию' });
    await expect(market.locator('[data-chart-fullscreen]')).toHaveCount(0);
    await expect.poll(() => page.evaluate(() => Boolean(document.fullscreenElement))).toBe(false);
    await expect(extend).toBeFocused();
    const extension = page.waitForRequest(request => request.url().endsWith('/bff/auth/session/extend') && request.method() === 'POST');
    await extend.click();
    await extension;
    await expect(warning).toBeHidden();
    await expect(turn).toBeVisible();
  });
}

test('восстановление свечей оставляет меню закрытым и сохраняет фокус графика', async ({ page }) => {
  const { market, refreshCandles } = await openMarket(page);
  const actions = market.getByRole('button', { name: 'Действия графика' });
  const menu = market.getByRole('menu');
  const chart = market.getByRole('group', { name: /^Свечной график XRPUSDT/ });

  await actions.press('Enter');
  await expect(menu).toBeVisible();
  await refreshCandles(false);
  await expect(actions).toBeDisabled();
  await expect(menu).toBeHidden();
  await chart.focus();
  await expect(chart).toBeFocused();

  await refreshCandles(true);
  await expect(actions).toBeEnabled();
  await expect(actions).toHaveAttribute('aria-expanded', 'false');
  await expect(menu).toBeHidden();
  await expect(chart).toBeFocused();

  await actions.press('Enter');
  await expect(menu.getByRole('menuitem', { name: 'Показать все уровни' })).toBeVisible();
});
