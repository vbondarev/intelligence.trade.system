import { expect, test, type Locator, type WebSocketRoute } from '@playwright/test';
import { evaluationFixture, positionChangeItem, positionFixture, timelinePageFixture, timelineSnapshotFixture } from '../src/test/positionFixtures';
import { loginThroughLanding } from './support';
import { MAIN_ID, mockBusinessData, mockPositionPage } from './uiMock';

const frameEnd = '\u001e';

async function groupColumns(container: Locator, grid: Locator, width: number, count: number) {
  await container.evaluate((element, requested) => { (element as HTMLElement).style.width = `${requested}px`; }, width);
  try {
    await expect.poll(() => container.evaluate((element) => Math.round(element.getBoundingClientRect().width))).toBe(width);
    await expect.poll(() => grid.evaluate((element) => {
      const firstRow = [...element.children].map((child) => child.getBoundingClientRect().top);
      return firstRow.filter((top) => Math.abs(top - firstRow[0]!) < 2).length;
    })).toBe(count);
  } finally {
    await container.evaluate((element) => { (element as HTMLElement).style.removeProperty('width'); });
  }
}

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
  await expect(card.getByRole('region', { name: 'Цена', exact: true })).toBeVisible();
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

for (const width of [320, 1440]) {
  test(`подсказка оценки доступна указателем и клавиатурой при ширине ${width} CSS px`, async ({ page, hasTouch }) => {
    test.skip(hasTouch, 'Наведение проверяется в настольном браузере');
    await page.setViewportSize({ width, height: 900 });
    await mockBusinessData(page);
    await mockPositionPage(page);
    await loginThroughLanding(page);
    await page.getByRole('link', { name: /^BTCUSDT/ }).click();
    const card = page.getByRole('region', { name: 'BTCUSDT', exact: true });
    const assess = card.getByRole('button', { name: 'Оценить позицию' });
    const hint = card.getByRole('tooltip').filter({ hasText: 'Оценить позицию' });
    await assess.hover();
    await expect(hint).toBeVisible();
    const bounds = await hint.boundingBox();
    expect(bounds).not.toBeNull();
    expect(bounds!.x).toBeGreaterThanOrEqual(0);
    expect(bounds!.x + bounds!.width).toBeLessThanOrEqual(width);
    await page.mouse.move(bounds!.x + bounds!.width / 2, bounds!.y + bounds!.height / 2, { steps: 8 });
    await expect(hint).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(hint).toBeHidden();
    await expect(card).toBeVisible();

    await page.mouse.move(1, 1);
    await assess.hover();
    await expect(hint).toBeVisible();
    await page.mouse.move(1, 1);
    await expect(hint).toBeHidden();
    await card.getByRole('button', { name: 'Закрыть карточку позиции' }).focus();
    await page.keyboard.press('Shift+Tab');
    await expect(assess).toBeFocused();
    await expect(hint).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(hint).toBeHidden();
    await expect(assess).toBeFocused();
    await expect(card).toBeVisible();
    await page.keyboard.press('Tab');
    await expect(assess).not.toBeFocused();
    await expect(hint).toBeHidden();
  });
}

for (const width of [320, 390]) {
  test(`подсказка недоступной оценки остаётся в viewport при ${width} CSS px`, async ({ page, hasTouch }) => {
    test.skip(hasTouch, 'Наведение проверяется в настольном браузере');
    await page.setViewportSize({ width, height: 900 });
    await mockBusinessData(page);
    await mockPositionPage(page);
    let release!: () => void;
    const pending = new Promise<void>((resolve) => { release = resolve; });
    await page.route('**/bff/me/positions/btc', async (route) => {
      await pending;
      await route.fulfill({ status: 503 });
    });
    const posts: string[] = [];
    page.on('request', (request) => {
      if (request.method() === 'POST' && new URL(request.url()).pathname === '/bff/me/positions/btc/evaluation') {
        posts.push(request.url());
      }
    });

    await loginThroughLanding(page);
    await page.getByRole('link', { name: /^BTCUSDT/ }).click();
    const card = page.getByRole('region', { name: 'BTCUSDT', exact: true });
    const assess = card.getByRole('button', { name: 'Оценить позицию' });
    const hint = card.getByRole('tooltip').filter({ hasText: 'Оценить позицию' });
    const close = card.getByRole('button', { name: 'Закрыть карточку позиции' });

    async function checkDisabledTooltip() {
      await expect(assess).toHaveAttribute('aria-disabled', 'true');
      await close.focus();
      await assess.hover();
      await expect(hint).toBeVisible();
      await expect(hint).toBeInViewport({ ratio: 1 });
      const bounds = await hint.boundingBox();
      expect(bounds).not.toBeNull();
      expect(bounds!.x).toBeGreaterThanOrEqual(0);
      expect(bounds!.x + bounds!.width).toBeLessThanOrEqual(width);
      await page.mouse.move(bounds!.x + bounds!.width / 2, bounds!.y + bounds!.height / 2, { steps: 8 });
      await expect(hint).toBeVisible();
      await page.mouse.move(1, 1);
      await expect(hint).toBeHidden();

      await close.focus();
      await page.keyboard.press('Shift+Tab');
      await expect(assess).toBeFocused();
      await expect(hint).toBeVisible();
      await page.keyboard.press('Enter');
      await page.keyboard.press('Escape');
      await expect(hint).toBeHidden();
      await expect(assess).toBeFocused();
      await expect(card).toBeVisible();
    }

    try {
      await expect(card.getByText('Загружаем позицию…')).toBeVisible();
      await checkDisabledTooltip();
    } finally {
      release();
    }
    await expect(card.getByText('Загружаем позицию…')).toBeHidden();
    await expect(card.getByRole('button', { name: 'Повторить', exact: true })).toBeVisible();
    await checkDisabledTooltip();
    expect(posts).toHaveLength(0);
  });
}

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
  await expect(card.getByRole('region', { name: 'Цена', exact: true })).toBeVisible();
  await expect(summary).toHaveAttribute('aria-selected', 'true');
  await expect(card.locator('.open-position-title')).toHaveText('BTCUSDTLONG');
  await expect(card.getByText('Bybit', { exact: true })).toBeVisible();
  const grid = card.getByRole('region', { name: 'Цена', exact: true }).locator('dl');
  await expect.poll(() => grid.evaluate((element) => getComputedStyle(element).gridTemplateColumns.split(' ').length)).toBe(2);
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
  for (const width of [320, 736, 1024]) {
    await page.setViewportSize({ width, height: 740 });
    for (const tab of [summary, market, history]) {
      await tab.click();
      await expect.poll(() => card.evaluate((element) => element.scrollWidth - element.clientWidth)).toBeLessThanOrEqual(1);
      await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1);
    }
  }
});

test('группы сводки и рынка меняют компоновку по внутренней ширине', async ({ page }) => {
  await page.setViewportSize({ width: 1024, height: 842 });
  await mockBusinessData(page);
  await mockPositionPage(page);
  await loginThroughLanding(page);
  await page.getByRole('link', { name: /^BTCUSDT/ }).click();
  const card = page.getByRole('region', { name: 'BTCUSDT', exact: true });
  const summary = card.locator('.open-position-summary');
  await expect(summary).toBeVisible();
  for (const width of [320, 736, 1024]) {
    await groupColumns(summary, summary.locator('.open-position-summary-levels'), width, width === 320 ? 1 : 3);
    await groupColumns(summary, summary.locator('.open-position-summary-parameters'), width, width === 320 ? 2 : 4);
  }
  const units = await summary.locator('dd > .open-position-unit').evaluateAll((elements) => elements.map((element) => ({
    weight: +getComputedStyle(element).fontWeight,
    color: getComputedStyle(element).color,
    valueWeight: +getComputedStyle(element.parentElement!).fontWeight,
  })));
  expect(units.length).toBeGreaterThan(6);
  expect(new Set(units.map(({ weight, color }) => `${weight}:${color}`)).size).toBe(1);
  expect(units.every(({ weight, valueWeight }) => weight === 400 && valueWeight > weight)).toBe(true);

  await card.getByRole('tab', { name: 'Рынок' }).click();
  const facts = card.locator('.open-position-market-facts');
  const legend = card.locator('.open-position-chart-legend');
  const price = facts.locator('.market-fact-price dd').first();
  const change = facts.locator('.market-fact-change dd').first();
  await expect(price).toBeVisible();
  await expect(legend).toBeVisible();
  expect(await price.evaluate((element) => parseFloat(getComputedStyle(element).fontSize)))
    .toBeGreaterThan(await change.evaluate((element) => parseFloat(getComputedStyle(element).fontSize)));
  const trends = card.locator('.open-position-trends');
  await card.getByText('Тренды и индикаторы', { exact: true }).click();
  await card.getByText('Деривативы и стакан', { exact: true }).click();
  const derivatives = card.locator('.open-position-derivatives');
  const orderFlow = derivatives.getByRole('region', { name: 'Стакан и сделки' });
  await expect(orderFlow.getByRole('heading', { name: 'Поток сделок' })).toBeVisible();
  await expect(orderFlow.getByRole('heading', { name: 'Дисбаланс стакана' })).toBeVisible();
  const actual = await trends.evaluate((element) => ({ width: element.getBoundingClientRect().width, rem: parseFloat(getComputedStyle(document.documentElement).fontSize) }));
  const expected = actual.width < actual.rem * 27 ? 1 : actual.width < actual.rem * 52 ? 2 : 4;
  await expect.poll(() => trends.locator('.timeframe-grid').evaluate((element) => getComputedStyle(element).gridTemplateColumns.split(' ').length)).toBe(expected);
  await expect(trends.getByRole('heading', { level: 4 })).toHaveText(['15m', '1h', '4h', '1d']);
  for (const width of [320, 736, 1024]) {
    await groupColumns(facts, facts.locator('dl'), width, width === 320 ? 2 : 4);
    await groupColumns(legend, legend.locator('.open-position-chart-legend-groups'), width, width === 320 ? 1 : 2);
    await groupColumns(trends, trends.locator('.timeframe-grid'), width, width === 320 ? 1 : width === 736 ? 2 : 4);
    await groupColumns(derivatives, derivatives.locator('.open-position-derivatives-grid'), width, width === 320 ? 1 : 2);
    await derivatives.evaluate((element, innerWidth) => { (element as HTMLElement).style.width = `${innerWidth}px`; }, width);
    const orderFlowLayout = await orderFlow.evaluate((element) => {
      const quotes = element.querySelector('.open-position-best-quotes')!;
      const rects = [...quotes.children].map((quote) => quote.getBoundingClientRect());
      return {
        row: rects.every((quote, index) => quote.top === rects[0]!.top && (index === 0 || quote.left >= rects[index - 1]!.right)),
        modeBelow: quotes.nextElementSibling!.getBoundingClientRect().top >= quotes.getBoundingClientRect().bottom,
        overflow: element.scrollWidth - element.clientWidth,
      };
    });
    expect(orderFlowLayout).toMatchObject({ row: true, modeBelow: true });
    expect(orderFlowLayout.overflow).toBeLessThanOrEqual(1);
    await derivatives.evaluate((element) => { (element as HTMLElement).style.removeProperty('width'); });
    await facts.evaluate((element, innerWidth) => { (element as HTMLElement).style.width = `${innerWidth}px`; }, width);
    const boxes = await facts.locator('dl > div').evaluateAll((items) => items.map((item) => item.getBoundingClientRect().toJSON()));
    const [priceBox, changeBox, volumeBox, fundingBox] = boxes;
    expect(volumeBox.x).toBeGreaterThan(changeBox.x);
    expect(volumeBox.y).toBeCloseTo(changeBox.y);
    if (width === 320) {
      expect(fundingBox.y).toBeCloseTo(priceBox.y);
      expect(changeBox.y).toBeGreaterThan(priceBox.y);
    }
    await facts.evaluate((element) => { (element as HTMLElement).style.removeProperty('width'); });
  }
});

test('история сохраняет фокус при пустом фильтре и продолжении, вмещает крупный текст', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 740 });
  await mockBusinessData(page);
  await mockPositionPage(page);
  const before = timelineSnapshotFixture({ stopLoss: 0.01234567, takeProfit: 1.12345678 });
  const updated = positionChangeItem('2026-10-12T09:00:00Z', {
    kind: 'updated', sequence: 12, before, after: {
      ...before, stopLoss: 0.034567899, takeProfit: 2.01234567, liquidationPrice: 0.0000001, leverage: 12,
    },
  });
  const next = positionChangeItem('2026-10-12T08:00:00Z', { kind: 'updated', sequence: 11 });
  const requests: URL[] = [];
  const cursor = 'next+page/2==';
  await page.route('**/bff/me/positions/btc/timeline?*', (route) => {
    const url = new URL(route.request().url());
    requests.push(url);
    const types = url.searchParams.getAll('type');
    const includesPositionChanges = types.length === 0 || types.includes('positionChange');
    const isContinuation = url.searchParams.has('cursor');
    const items = includesPositionChanges ? [isContinuation ? next : updated] : [];
    return route.fulfill({ json: timelinePageFixture(items, includesPositionChanges && !isContinuation ? cursor : null) });
  });
  await loginThroughLanding(page);
  await page.getByRole('link', { name: /^BTCUSDT/ }).click();
  await page.getByRole('tab', { name: 'История' }).click();
  const history = page.getByRole('region', { name: 'История позиции' });
  const events = history.getByRole('article');
  await expect(events).toHaveCount(1);
  const filter = history.getByRole('checkbox', { name: 'Изменения позиции' });
  for (let attempt = 0; attempt < 2; attempt++) {
    await filter.focus();
    await filter.press('Space');
    await expect(history.getByRole('status')).toHaveCount(1);
    await expect(history.getByRole('status')).toHaveText('Событий выбранных типов нет.');
    await expect(filter).toBeFocused();
    await filter.press('Space');
    await expect(events).toHaveCount(1);
    await expect(history.getByRole('status')).toBeEmpty();
  }
  const load = history.getByRole('button', { name: 'Показать ещё' });
  await load.focus();
  await load.press('Enter');
  await expect(events).toHaveCount(2);
  expect(requests.at(-1)?.searchParams.get('cursor')).toBe(cursor);
  await expect(load).toHaveCount(0);
  await expect(history.getByRole('button', { name: 'Обновить' })).toBeFocused();

  const first = events.first().getByRole('button');
  const second = events.last().getByRole('button');
  await expect(first).toHaveAttribute('aria-expanded', 'false');
  await first.press('Enter');
  await expect(first).toHaveAttribute('aria-expanded', 'true');
  await second.press('Space');
  await expect(first).toHaveAttribute('aria-expanded', 'false');
  await expect(second).toHaveAttribute('aria-expanded', 'true');
  await first.click();
  const typography = await page.addStyleTag({
    content: '.position-timeline-preview :is(.position-timeline-item-trigger, .position-timeline-time, th, td) { font-size: 24px; }',
  });
  await expect(history.getByRole('table')).toBeVisible();
  const borders = await history.evaluate((element) => {
    const limit = element.getBoundingClientRect().right;
    return {
      overflow: element.scrollWidth - element.clientWidth,
      visibleOverflow: [...element.querySelectorAll('*')].map((child) => ({
        label: child.className || child.tagName,
        beyond: Math.round(child.getBoundingClientRect().right - limit),
      })).filter(({ beyond }) => beyond > 1),
    };
  });
  expect(borders.overflow, JSON.stringify(borders.visibleOverflow)).toBeLessThanOrEqual(1);
  const unbroken = history.locator('.position-timeline-time, .position-timeline-changes thead th');
  expect(await unbroken.evaluateAll((elements) => elements.every((element) => getComputedStyle(element).whiteSpace === 'nowrap'))).toBe(true);
  const headings = history.getByRole('columnheader');
  expect(await headings.evaluateAll((elements) => elements.every((element) => element.scrollWidth <= element.clientWidth + 1))).toBe(true);
  await typography.evaluate((element) => element.parentNode?.removeChild(element));
});
