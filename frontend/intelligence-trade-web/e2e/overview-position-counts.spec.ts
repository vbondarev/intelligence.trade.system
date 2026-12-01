import { expect, test, type WebSocketRoute } from '@playwright/test';
import { loginThroughLanding } from './support';
import { MAIN_ID, mockBusinessData } from './uiMock';

const OTHER_ID = '6b1d2c3e-4f5a-4b6c-8d7e-9f0a1b2c3d4e';
const FRAME_END = '\u001e';

function invocation(target: string, args: unknown[] = []) {
  return JSON.stringify({ type: 1, target, arguments: args }) + FRAME_END;
}

test('замер GET счётчиков при серии realtime-событий', async ({ page }, testInfo) => {
  await mockBusinessData(page);
  let hub: WebSocketRoute | undefined;
  let acknowledged = false;
  await page.routeWebSocket('**/bff/hubs/v1/updates', (socket) => {
    hub = socket;
    socket.onMessage((message) => {
      if (typeof message === 'string' && message.includes('"protocol":"json"')) {
        socket.send('{}' + FRAME_END);
        acknowledged = true;
      }
    });
  });

  let reads = 0;
  let active = 0;
  let maxActive = 0;
  let holdNext: Promise<void> | undefined;
  await page.route(`**/bff/me/exchange-accounts/${MAIN_ID}/position-counts`, async (route) => {
    reads += 1;
    active += 1;
    maxActive = Math.max(maxActive, active);
    const pending = holdNext;
    holdNext = undefined;
    try {
      await pending;
      await route.fulfill({ json: { currentPositionCount: 3, closedPositionCount: 2 } });
    } finally {
      active -= 1;
    }
  });
  const emit = (accountId: string, count = 1) => {
    hub!.send(invocation('portfolio.updated', [{ exchangeAccountId: accountId }]).repeat(count));
  };
  const finishReads = async () => { await expect.poll(() => active).toBe(0); };
  const report: { scenario: string; events: number; durationMs: number; requests: number; maxConcurrent: number }[] = [];
  const record = (scenario: string, events: number, started: number, before: number) => {
    report.push({ scenario, events, durationMs: Math.round(performance.now() - started), requests: reads - before, maxConcurrent: maxActive });
    maxActive = 0;
  };

  const initialStarted = performance.now();
  await loginThroughLanding(page);
  await expect(page.getByRole('button', { name: 'Открытые 3', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Закрытые 2', exact: true })).toBeVisible();
  await expect.poll(() => acknowledged).toBe(true);
  await finishReads();
  expect(reads).toBe(1);
  record('Начальная загрузка с входом', 0, initialStarted, 0);

  hub!.send(invocation('bff.realtime.ready'));
  await expect.poll(() => reads).toBe(2);
  await finishReads();
  maxActive = 0;

  const heldStarted = performance.now();
  const beforeHeld = reads;
  let release!: () => void;
  holdNext = new Promise<void>((resolve) => { release = resolve; });
  try {
    emit(MAIN_ID);
    await expect.poll(() => active).toBe(1);
    emit(MAIN_ID, 24);
    // Даём доставленным кадрам попасть в планировщик до завершения удерживаемого ответа.
    await new Promise((resolve) => setTimeout(resolve, 350));
    expect(reads - beforeHeld).toBe(1);
  } finally {
    release();
  }
  await expect.poll(() => reads - beforeHeld).toBe(2);
  await finishReads();
  record('Серия с удержанием ответа', 25, heldStarted, beforeHeld);

  const steadyStarted = performance.now();
  const beforeSteady = reads;
  for (let event = 0; event < 12; event += 1) {
    emit(MAIN_ID);
    await new Promise((resolve) => setTimeout(resolve, 80));
  }
  // Учитываем последнее 250-мс окно после плановой отправки событий.
  await new Promise((resolve) => setTimeout(resolve, 400));
  await finishReads();
  expect(reads - beforeSteady).toBeGreaterThan(0);
  expect(reads - beforeSteady).toBeLessThan(12);
  record('Равномерная серия с быстрыми ответами', 12, steadyStarted, beforeSteady);

  const foreignStarted = performance.now();
  const beforeForeign = reads;
  emit(OTHER_ID, 25);
  await new Promise((resolve) => setTimeout(resolve, 500));
  expect(reads).toBe(beforeForeign);
  record('Серия portfolio.updated другого счёта', 25, foreignStarted, beforeForeign);
  expect(report.every((item) => item.maxConcurrent <= 1)).toBe(true);
  const result = JSON.stringify({ project: testInfo.project.name, results: report }, null, 2);
  console.log(result);
  await testInfo.attach('Замер запросов счётчиков', { body: result, contentType: 'application/json' });
});
