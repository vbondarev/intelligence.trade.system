import { expect, test, type Page, type WebSocketRoute } from '@playwright/test';
import { candleFixture, candlesFixture, marketFixture, positionFixture } from '../src/test/positionFixtures';
import { MAIN_ID, mockBusinessData, mockPositionPage } from './uiMock';

async function openMarket(page: Page, missingFunding = false) {
  let hub: WebSocketRoute | undefined;
  let candlesAvailable = true;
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
  const market = marketFixture({ positionId: 'btc', symbol: 'XRPUSDT' });
  await page.route('**/bff/me/positions/btc/market', route => missingFunding
    ? route.fulfill({ status: 503 })
    : route.fulfill({ json: { ...market, derivatives: { ...market.derivatives, fundingRate: 0 } } }));
  await page.route('**/bff/me/positions/btc', route => route.fulfill({
    json: positionFixture({ id: 'btc', symbol: 'XRPUSDT', side: 'short', liquidationPrice: 139.78232036, averageEntryPrice: 0.935 }),
  }));
  await page.route('**/bff/me/positions/btc/candles?*', route => {
    const interval = new URL(route.request().url()).searchParams.get('interval') ?? '1h';
    const minutes = { '15m': 15, '1h': 60, '4h': 240, '1d': 1440 }[interval] ?? 60;
    const samples = Array.from({ length: 80 }, (_, index) => {
      const time = new Date(Date.UTC(2026, 9, 12) - (79 - index) * minutes * 60_000).toISOString();
      const open = 0.935 + Math.sin(index / 4) * 0.004;
      return { ...candleFixture(time), open, high: open + .002, low: open - .001, close: open + .001 };
    });
    const items = !candlesAvailable || (missingFunding && interval === '4h') ? [] : samples;
    return route.fulfill({ json: { ...candlesFixture(interval, items), symbol: 'XRPUSDT' } });
  });
  await page.goto(`/app?account=${MAIN_ID}`);
  await page.getByRole('link', { name: /^BTCUSDT/ }).click();
  await page.getByRole('tab', { name: 'Рынок' }).click();
  return {
    market: page.getByRole('tabpanel', { name: 'Рынок' }),
    async refreshCandles(available: boolean) {
      await expect.poll(() => hub !== undefined).toBe(true);
      candlesAvailable = available;
      hub?.send(JSON.stringify({ type: 1, target: 'bff.realtime.ready', arguments: [] }) + '\u001e');
    },
  };
}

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
    await expect(market.getByRole('list', { name: 'Ценовые уровни' })).toContainText('139,78232036');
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
  await expect(market.getByText('Нет данных', { exact: true })).toBeVisible();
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
