import { expect, test, type WebSocketRoute } from '@playwright/test';
import { evaluationFixture, positionFixture } from '../src/test/positionFixtures';
import { loginThroughLanding } from './support';
import { MAIN_ID, mockBusinessData, mockPositionPage } from './uiMock';

const frameEnd = '\u001e';

function eventFrame(target: string, args: unknown[] = []) {
  return JSON.stringify({ type: 1, target, arguments: args }) + frameEnd;
}

test('карточка сохраняет скрытую историю и обновляет её один раз после события позиции', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 740 });
  await mockBusinessData(page);
  const timelineReads = await mockPositionPage(page);
  let positionReads = 0;
  await page.route('**/bff/me/positions/btc', async (route) => {
    positionReads += 1;
    await route.fulfill({ json: positionFixture({ id: 'btc', exchangeAccountId: MAIN_ID }) });
  });

  let hub: WebSocketRoute | undefined;
  let connected = false;
  await page.routeWebSocket('**/bff/hubs/v1/updates', (socket) => {
    hub = socket;
    socket.onMessage((message) => {
      if (typeof message === 'string' && message.includes('"protocol":"json"')) {
        socket.send('{}' + frameEnd);
        connected = true;
      }
    });
  });
  const posts: string[] = [];
  page.on('request', (request) => {
    if (request.method() === 'POST' && request.url().includes('/positions/btc/evaluation')) {
      posts.push(request.url());
    }
  });

  await loginThroughLanding(page);
  await expect.poll(() => connected).toBe(true);
  hub!.send(eventFrame('bff.realtime.ready'));
  await page.getByRole('link', { name: /^BTCUSDT/ }).click();
  const card = page.getByRole('region', { name: 'BTCUSDT', exact: true });
  const summary = card.getByRole('tab', { name: 'Сводка' });
  const history = card.getByRole('tab', { name: 'История' });
  const events = card.getByRole('list', { name: 'События истории позиции' });
  await expect(card.getByRole('region', { name: 'Цена и объём' })).toBeVisible();
  expect(timelineReads).toHaveLength(0);

  await history.click();
  await expect(events.getByRole('article')).toHaveCount(3);
  expect(timelineReads).toHaveLength(1);
  await summary.click();
  await history.click();
  await expect(events.getByRole('article')).toHaveCount(3);
  expect(timelineReads).toHaveLength(1);

  await summary.click();
  const readsBeforeEvent = positionReads;
  hub!.send(eventFrame('position.updated', [{ positionId: 'btc' }]));
  await expect.poll(() => positionReads).toBeGreaterThan(readsBeforeEvent);
  expect(timelineReads).toHaveLength(1);
  await history.click();
  await expect.poll(() => timelineReads.length).toBe(2);
  await expect(events.getByRole('article')).toHaveCount(3);
  expect(posts).toEqual([]);
});

test('иконка оценки остаётся в шапке, держит фокус и показывает подтверждённый результат', async ({ page }) => {
  await mockBusinessData(page);
  await mockPositionPage(page);
  let posts = 0;
  let release!: () => void;
  const pending = new Promise<void>((resolve) => { release = resolve; });
  await page.route('**/bff/me/positions/btc/evaluation', async (route) => {
    if (route.request().method() !== 'POST') {
      await route.fulfill({ status: 204 });
      return;
    }
    posts += 1;
    await pending;
    const evaluation = evaluationFixture({ positionId: 'btc' });
    await route.fulfill({ json: evaluation });
  });
  await loginThroughLanding(page);
  await page.getByRole('link', { name: /^BTCUSDT/ }).click();
  const card = page.getByRole('region', { name: 'BTCUSDT', exact: true });
  const assessment = card.getByRole('region', { name: 'Рекомендация', exact: true });
  const assess = card.getByRole('button', { name: 'Оценить позицию' });
  try {
    await expect(assessment.getByText('Оценка ещё не проводилась')).toBeVisible();
    await card.getByRole('tab', { name: 'Рынок' }).click();
    await assess.focus();
    await assess.press('Enter');
    await expect(assess).toBeFocused();
    await expect(assess).toHaveAttribute('aria-disabled', 'true');
    await expect(assess).toHaveAttribute('aria-busy', 'true');
    await expect(assess).toHaveCSS('border-top-style', 'dashed');
    await expect.poll(() => posts).toBe(1);
    await assess.press('Enter');
    expect(posts).toBe(1);
  } finally {
    release();
  }
  const action = assessment.getByText('Удерживать', { exact: true }).filter({ visible: true });
  await expect(action).toBeVisible();
  await expect(assess).toHaveAttribute('aria-disabled', 'false');
  await expect(assess).toHaveAttribute('aria-busy', 'false');
  await expect(assess).toBeFocused();
  await card.getByRole('tab', { name: 'История' }).click();
  await expect(action).toBeVisible();
  await expect(assess).toBeVisible();
});

test('компоновка открытой карточки во всех вкладках совпадает с согласованной структурой', async ({ page }, testInfo) => {
  const mobile = testInfo.project.name === 'mobile-webkit';
  await page.setViewportSize(mobile ? { width: 390, height: 844 } : { width: 1707, height: 842 });
  await mockBusinessData(page);
  await mockPositionPage(page);
  await loginThroughLanding(page);
  await page.getByRole('link', { name: /^BTCUSDT/ }).click();
  const card = page.getByRole('region', { name: 'BTCUSDT', exact: true });
  const summary = card.getByRole('tab', { name: 'Сводка' });
  const market = card.getByRole('tab', { name: 'Рынок' });
  const history = card.getByRole('tab', { name: 'История' });
  await expect(card.getByRole('region', { name: 'Цена и объём' })).toBeVisible();
  await expect(summary).toHaveAttribute('aria-selected', 'true');
  await expect(card.locator('.open-position-title')).toHaveText('BTCUSDTLONG');
  await expect(card.getByText('Bybit', { exact: true })).toBeVisible();
  const grid = card.getByRole('region', { name: 'Цена и объём' }).locator('dl');
  await expect.poll(() => grid.evaluate((element) => getComputedStyle(element).gridTemplateColumns.split(' ').length)).toBe(mobile ? 2 : 3);
  if (!mobile) {
    const assess = card.getByRole('button', { name: 'Оценить позицию' });
    const restingFill = await assess.evaluate((element) => getComputedStyle(element).backgroundColor);
    await assess.hover();
    await expect(assess).not.toHaveCSS('background-color', restingFill);
    await page.mouse.move(0, 0);
  }

  async function capture(name: string) {
    const sizes = await card.evaluate((element) => ({
      cardWidth: Math.round(element.getBoundingClientRect().width),
      scrollWidth: element.scrollWidth,
      clientWidth: element.clientWidth,
      viewport: innerWidth,
    }));
    expect(sizes.scrollWidth).toBeLessThanOrEqual(sizes.clientWidth + 1);
    const nameWithSize = `${name}-viewport-${sizes.viewport}-card-${sizes.cardWidth}.png`;
    await expect(page.locator('.skip-link')).not.toBeFocused();
    const image = await card.screenshot({
      path: testInfo.outputPath(nameWithSize),
      animations: 'disabled',
      scale: 'css',
      style: '.skip-link:not(:focus-visible) { visibility: hidden; }',
    });
    await testInfo.attach(nameWithSize, { body: image, contentType: 'image/png' });
  }

  await capture('summary');
  await summary.press('ArrowRight');
  await expect(market).toBeFocused();
  await expect(market).toHaveCSS('outline-style', 'solid');
  await expect(summary).toHaveAttribute('aria-selected', 'true');
  await market.press('Enter');
  const marketPanel = card.getByRole('tabpanel', { name: 'Рынок' });
  await expect(marketPanel.getByText('Изменение за 24 ч', { exact: true })).toBeVisible();
  await expect(marketPanel.getByText('Funding Rate', { exact: true })).toBeVisible();
  await expect(marketPanel.locator('canvas').first()).toBeVisible();
  await capture('market');
  await marketPanel.getByRole('button', { name: '4 ч' }).click();
  await history.click();
  const timeline = card.getByRole('list', { name: 'События истории позиции' });
  const event = timeline.getByRole('button', { name: /Изменение позиции/ }).first();
  await event.click();
  await expect(event).toHaveAttribute('aria-expanded', 'true');
  await capture('history');
  await market.click();
  await expect(marketPanel.getByRole('button', { name: '4 ч' })).toHaveAttribute('aria-pressed', 'true');
  await market.press('ArrowRight');
  await expect(history).toBeFocused();
  await history.press('Space');
  await expect(event).toHaveAttribute('aria-expanded', 'true');
  if (mobile) {
    await page.setViewportSize({ width: 320, height: 740 });
    for (const tab of [summary, market, history]) {
      await tab.click();
      await expect.poll(() => card.evaluate((element) => element.scrollWidth - element.clientWidth)).toBeLessThanOrEqual(1);
    }
  }
});
