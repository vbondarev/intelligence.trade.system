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
    await expect.poll(() => posts).toBe(1);
    await assess.press('Enter');
    expect(posts).toBe(1);
  } finally {
    release();
  }
  const action = assessment.getByText('Удерживать', { exact: true }).filter({ visible: true });
  await expect(action).toBeVisible();
  await expect(assess).toHaveAttribute('aria-disabled', 'false');
  await expect(assess).toBeFocused();
  await card.getByRole('tab', { name: 'История' }).click();
  await expect(action).toBeVisible();
  await expect(assess).toBeVisible();
});
