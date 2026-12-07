import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { resolve } from 'node:path';
import { expect, test, type Request } from '@playwright/test';
import { loginThroughLanding } from './support';

declare global {
  interface Window { __realtimeTestSocket?: WebSocket; __realtimePageMarker?: string; __realtimeOnlineAt?: number }
}

const enabled = process.env.REALTIME_E2E_ENABLED === 'true';
const composeFile = process.env.REALTIME_E2E_COMPOSE_FILE ?? 'backend/compose.yaml';
const project = process.env.REALTIME_E2E_COMPOSE_PROJECT;
const overlay = process.env.REALTIME_E2E_COMPOSE_OVERRIDE_FILE;
const repository = resolve(process.cwd(), '../..');
const composeArgs = [
  'compose',
  ...(project ? ['-p', project] : []),
  '-f', composeFile,
  ...(overlay ? ['-f', overlay] : []),
  '--profile', 'ci',
];

function changeState(userId: string, accountId: string, name: string) {
  const args = [...composeArgs,
    'run', '--rm', '--no-deps', '-e', `REALTIME_E2E_USER_ID=${userId}`,
    '-e', `REALTIME_E2E_ACCOUNT_ID=${accountId}`, '-e', `REALTIME_E2E_NAME=${name}`, 'realtime-e2e-driver'];
  execFileSync('docker', args, { cwd: repository, timeout: 120000, stdio: 'pipe' });
}

test('persisted outbox update and missed event recover through the browser', async ({ page, context }) => {
  test.skip(!enabled, 'Требуется disposable Compose с realtime E2E driver.');
  test.setTimeout(180000);
  await page.addInitScript(() => {
    const OriginalWebSocket = window.WebSocket;
    class TrackedWebSocket extends OriginalWebSocket {
      constructor(url: string | URL, protocols?: string | string[]) {
        super(url, protocols);
        if (String(url).includes('/bff/hubs/v1/updates')) window.__realtimeTestSocket = this;
      }
    }
    window.WebSocket = TrackedWebSocket;
  });
  let readyCount = 0;
  const mutations: string[] = [];
  page.on('websocket', (socket) => {
    if (socket.url().includes('/bff/hubs/v1/updates')) socket.on('framereceived', (frame) => {
      if (typeof frame.payload === 'string' && frame.payload.includes('bff.realtime.ready')) readyCount += 1;
    });
  });
  page.on('request', (request) => {
    if (request.method() === 'POST' && /\/(sync|evaluation)(\?|$)/.test(request.url())) mutations.push(request.url());
  });

  await loginThroughLanding(page);
  await expect.poll(() => readyCount, { timeout: 20000 }).toBeGreaterThan(0);
  const readyBeforeExtension = readyCount;
  const antiforgery = await page.request.get('/bff/auth/antiforgery');
  expect(antiforgery.ok()).toBe(true);
  const { requestToken } = await antiforgery.json() as { requestToken: string };
  const extension = await page.request.post('/bff/auth/session/extend', { headers: { 'X-CSRF-TOKEN': requestToken } });
  expect(extension.ok()).toBe(true);
  expect(readyCount).toBe(readyBeforeExtension);
  const userId = await page.evaluate(async () => {
    const session = await (await fetch('/bff/auth/session', { credentials: 'same-origin' })).json() as { user: { userId: string } };
    return session.user.userId;
  });
  const accountId = randomUUID();
  const suffix = accountId.replaceAll('-', '').slice(0, 8);
  const title = (phase: string) => `${phase} ${suffix}`;
  changeState(userId, accountId, 'G07 initial');
  try {
    await page.goto('/app/settings/connections');
    await expect(page.getByRole('heading', { name: title('G07 initial') })).toBeVisible();
    await expect.poll(() => readyCount, { timeout: 20000 }).toBeGreaterThan(1);
    await page.evaluate(() => { window.__realtimePageMarker = 'same-document'; });
    changeState(userId, accountId, 'G07 changed');
    await expect(page.getByRole('heading', { name: title('G07 changed') })).toBeVisible({ timeout: 30000 });

    const beforeReconnect = readyCount;
    await context.setOffline(true);
    await page.evaluate(() => window.__realtimeTestSocket?.close());
    changeState(userId, accountId, 'G07 recovered');
    await context.setOffline(false);
    await expect.poll(() => readyCount, { timeout: 45000 }).toBeGreaterThan(beforeReconnect);
    await expect(page.getByRole('heading', { name: title('G07 recovered') })).toBeVisible({ timeout: 30000 });
    expect(await page.evaluate(() => window.__realtimePageMarker)).toBe('same-document');
    expect(mutations).toEqual([]);
  } finally {
    changeState(userId, accountId, 'cleanup');
  }
});

test('пауза сохраняет снимок, пока реальный транспорт восстанавливается и читает REST', async ({ page, context }) => {
  test.skip(!enabled, 'Требуется disposable Compose с realtime E2E driver.');
  test.setTimeout(180000);
  await page.addInitScript(() => {
    const Original = window.WebSocket;
    window.WebSocket = class extends Original {
      constructor(url: string | URL, protocols?: string | string[]) {
        super(url, protocols);
        if (String(url).includes('/bff/hubs/v1/updates')) window.__realtimeTestSocket = this;
      }
    };
  });
  let ready = 0;
  let events = 0;
  page.on('websocket', (socket) => {
    if (!socket.url().includes('/bff/hubs/v1/updates')) return;
    socket.on('framereceived', ({ payload }) => {
      if (typeof payload !== 'string') return;
      if (payload.includes('bff.realtime.ready')) ready += 1;
      if (payload.includes('exchangeAccount.updated')) events += 1;
    });
  });

  await loginThroughLanding(page);
  const session = await (await page.request.get('/bff/auth/session')).json() as { user: { userId: string } };
  const accountId = randomUUID();
  const suffix = accountId.replaceAll('-', '').slice(0, 8);
  const account = (phase: string) => page.getByRole('heading', { name: `G07 ${phase} ${suffix}` });
  changeState(session.user.userId, accountId, 'G07 initial');
  try {
    await page.goto('/app/settings/connections');
    await expect(account('initial')).toBeVisible();
    await expect.poll(() => page.evaluate(() => window.__realtimeTestSocket?.readyState === WebSocket.OPEN)).toBe(true);
    const pause = page.getByRole('button', { name: 'Приостановить автообновление' });
    await pause.focus();
    await page.keyboard.press('Space');
    const resume = page.getByRole('button', { name: 'Возобновить автообновление' });
    await expect(resume).toBeFocused();
    const beforeEvents = events;
    changeState(session.user.userId, accountId, 'G07 changed');
    await expect.poll(() => events, { timeout: 30000 }).toBeGreaterThan(beforeEvents);
    await expect(account('initial')).toBeVisible();
    await expect(account('changed')).toHaveCount(0);

    const beforeReady = ready;
    await context.setOffline(true);
    await page.evaluate(async () => {
      const socket = window.__realtimeTestSocket!;
      if (socket.readyState === WebSocket.CLOSED) return;
      await new Promise<void>((resolve) => { socket.addEventListener('close', () => resolve(), { once: true }); socket.close(); });
    });
    changeState(session.user.userId, accountId, 'G07 recovered');
    const recoveryRead = page.waitForResponse((response) =>
      response.ok() && new URL(response.url()).pathname === '/bff/me/exchange-accounts', { timeout: 45000 });
    await context.setOffline(false);
    await expect.poll(() => ready, { timeout: 45000 }).toBeGreaterThan(beforeReady);
    const snapshot = await (await recoveryRead).json() as { items: { id: string; displayName: string }[] };
    expect(snapshot.items.find(({ id }) => id === accountId)?.displayName).toBe(`G07 recovered ${suffix}`);
    await expect(account('initial')).toBeVisible();
    await expect(account('recovered')).toHaveCount(0);
    await expect(resume).toBeFocused();

    await page.keyboard.press('Enter');
    await expect(account('recovered')).toBeVisible();
    await expect(pause).toBeFocused();
    changeState(session.user.userId, accountId, 'G07 changed');
    await expect(account('changed')).toBeVisible({ timeout: 30000 });
  } finally {
    await context.setOffline(false);
    changeState(session.user.userId, accountId, 'cleanup');
  }
});

function positionPhase(userId: string, accountId: string, positionId: string, phase: string, eventId: string) {
  const args = [...composeArgs,
    'run', '--rm', '--no-deps', '-e', 'REALTIME_E2E_SCENARIO=position', '-e', `REALTIME_E2E_USER_ID=${userId}`,
    '-e', `REALTIME_E2E_ACCOUNT_ID=${accountId}`, '-e', `REALTIME_E2E_POSITION_ID=${positionId}`,
    '-e', `REALTIME_E2E_PHASE=${phase}`, '-e', `REALTIME_E2E_EVENT_ID=${eventId}`, 'realtime-e2e-driver'];
  execFileSync('docker', args, { cwd: repository, timeout: 120000, stdio: 'pipe' });
}

test('позиция обновляется через outbox и восстанавливается после пропущенного события', async ({ page, context, browser }) => {
  test.skip(!enabled, 'Требуется disposable Compose с realtime E2E driver.');
  test.setTimeout(240000);
  await page.addInitScript(() => {
    window.addEventListener('online', () => { window.__realtimeOnlineAt = Date.now(); });
    const Original = window.WebSocket;
    class Tracked extends Original {
      constructor(url: string | URL, protocols?: string | string[]) {
        super(url, protocols);
        if (String(url).includes('/bff/hubs/v1/updates')) window.__realtimeTestSocket = this;
      }
    }
    window.WebSocket = Tracked;
  });
  let ready = 0;
  const positionEvents: string[] = [];
  let listGets = 0;
  let detailGets = 0;
  const detailRequests = new Map<object, number>();
  const successfulDetailReads: number[] = [];
  const timelineRequests = new Map<Request, { startedAt: number; readyAtStart: number }>();
  const successfulTimelineReads: { startedAt: number; readyAtStart: number }[] = [];
  const mutations: string[] = [];
  const accountId = randomUUID();
  const positionId = randomUUID();
  page.on('websocket', (socket) => {
    if (socket.url().includes('/bff/hubs/v1/updates')) socket.on('framereceived', ({ payload }) => {
      if (typeof payload !== 'string') return;
      if (payload.includes('bff.realtime.ready')) ready++;
      if (payload.includes('position.updated') && payload.includes(positionId)) positionEvents.push(payload);
    });
  });
  page.on('request', (request) => {
    const url = new URL(request.url());
    if (request.method() === 'GET' && url.pathname === '/bff/me/positions') listGets++;
    if (request.method() === 'GET' && url.pathname === `/bff/me/positions/${positionId}`) {
      detailGets++;
      detailRequests.set(request, Date.now());
    }
    if (request.method() === 'GET' && url.pathname === `/bff/me/positions/${positionId}/timeline`) {
      timelineRequests.set(request, { startedAt: Date.now(), readyAtStart: ready });
    }
    if (request.method() === 'POST' && /\/(sync|evaluation)(\?|$)/.test(request.url())) mutations.push(request.url());
  });
  page.on('response', (response) => {
    const startedAt = detailRequests.get(response.request());
    if (startedAt !== undefined && response.ok()) successfulDetailReads.push(startedAt);
    const timelineRead = timelineRequests.get(response.request());
    if (timelineRead && response.ok()) successfulTimelineReads.push(timelineRead);
  });
  await loginThroughLanding(page);
  await expect.poll(() => ready, { timeout: 20000 }).toBeGreaterThan(0);
  const userId = await page.evaluate(async () => {
    const session = await (await fetch('/bff/auth/session', { credentials: 'same-origin' })).json() as { user: { userId: string } };
    return session.user.userId;
  });
  try {
    const initialEvent = randomUUID();
    positionPhase(userId, accountId, positionId, 'initial', initialEvent);
    positionPhase(userId, accountId, positionId, 'wait-processed', initialEvent);
    await expect.poll(() => positionEvents.some((event) => event.includes(initialEvent)), { timeout: 30000 }).toBe(true);
    await page.goto(`/app?account=${accountId}&side=long&symbol=BTCUSDT`);
    const card = page.getByRole('link', { name: /BTCUSDT.*1.*Long/i });
    await expect(card).toBeVisible({ timeout: 30000 });
    await expect.poll(() => ready, { timeout: 20000 }).toBeGreaterThan(1);
    await page.evaluate(() => { window.__realtimePageMarker = 'position-document'; });
    const beforeList = listGets;
    await expect.poll(() => page.evaluate(() => window.__realtimeTestSocket?.readyState)).toBe(1);
    const changedEvent = randomUUID();
    positionPhase(userId, accountId, positionId, 'changed', changedEvent);
    await expect.poll(() => positionEvents.some((event) => event.includes(changedEvent)), { timeout: 30000 }).toBe(true);
    await expect.poll(() => listGets).toBeGreaterThan(beforeList);
    const updatedCard = page.getByRole('link', { name: /BTCUSDT.*2.*Long/i });
    await expect(updatedCard).toBeVisible();
    const url = new URL(page.url());
    expect(url.searchParams.get('account')).toBe(accountId);
    expect(url.searchParams.get('side')).toBe('long');
    expect(url.searchParams.get('symbol')).toBe('BTCUSDT');
    await updatedCard.click();
    await expect(page).toHaveURL(url.href);
    const preview = page.getByRole('region', { name: 'BTCUSDT', exact: true });
    const size = preview.getByText('Параметры позиции', { exact: true }).locator('..')
      .getByText('Размер', { exact: true }).locator('..').locator('dd');
    await expect(size).toHaveText('2 BTC');
    const timelineName = /История позиции$/;
    const timeline = preview.getByRole('region', { name: timelineName });
    const timelineToggle = preview.getByRole('tab', { name: 'История' });
    const changedTimelineItem = timeline.getByRole('button', { name: /Размер позиции увеличился: 1 → 2/ });
    const recoveredTimelineItem = timeline.getByRole('button', { name: /Размер позиции увеличился: 2 → 3/ });
    await timelineToggle.click();
    await expect(timelineToggle).toHaveAttribute('aria-selected', 'true');
    await expect(changedTimelineItem).toBeVisible();
    await expect(recoveredTimelineItem).toHaveCount(0);

    let beforeDetail: number;
    let beforeReady: number;
    const observerContext = await browser.newContext({ baseURL: process.env.WEB_BASE_URL ?? 'http://localhost:8082' });
    try {
      const observer = await observerContext.newPage();
      let observerReady = false;
      const observedEvents: string[] = [];
      observer.on('websocket', (socket) => {
        if (socket.url().includes('/bff/hubs/v1/updates')) socket.on('framereceived', ({ payload }) => {
          if (typeof payload !== 'string') return;
          if (payload.includes('bff.realtime.ready')) observerReady = true;
          if (payload.includes('position.updated') && payload.includes(positionId)) observedEvents.push(payload);
        });
      });
      await loginThroughLanding(observer);
      await expect.poll(() => observerReady, { timeout: 20000 }).toBe(true);
      await expect.poll(() => page.evaluate(() => window.__realtimeTestSocket?.readyState)).toBe(1);
      beforeDetail = detailGets;
      beforeReady = ready;
      await context.setOffline(true);
      await page.evaluate(async () => {
        const socket = window.__realtimeTestSocket;
        if (!socket) throw new Error('Realtime WebSocket отсутствует.');
        if (socket.readyState === WebSocket.CLOSED) return;
        await new Promise<void>((resolve) => { socket.addEventListener('close', () => resolve(), { once: true }); socket.close(); });
      });
      expect(await page.evaluate(() => window.__realtimeTestSocket?.readyState)).toBe(3);
      const eventId = randomUUID();
      positionPhase(userId, accountId, positionId, 'recovered', eventId);
      positionPhase(userId, accountId, positionId, 'wait-processed', eventId);
      await expect.poll(() => observedEvents.some((event) => event.includes(eventId)), { timeout: 30000 }).toBe(true);
      await expect(recoveredTimelineItem).toHaveCount(0);
    } finally {
      await observerContext.close();
    }
    await context.setOffline(false);
    const onlineAt = await page.evaluate(() => window.__realtimeOnlineAt);
    expect(onlineAt).toBeDefined();
    await expect.poll(() => ready, { timeout: 45000 }).toBeGreaterThan(beforeReady);
    await expect.poll(() => detailGets).toBeGreaterThan(beforeDetail);
    await expect.poll(() => successfulDetailReads.some((startedAt) => startedAt >= onlineAt!), { timeout: 30000 }).toBe(true);
    await expect.poll(() => successfulTimelineReads.some(({ startedAt, readyAtStart }) =>
      startedAt >= onlineAt! && readyAtStart > beforeReady,
    ), { timeout: 30000 }).toBe(true);
    await expect(recoveredTimelineItem).toBeVisible({ timeout: 30000 });
    await expect(timelineToggle).toHaveAttribute('aria-selected', 'true');
    await expect(size).toHaveText('3 BTC', { timeout: 30000 });
    expect(await page.evaluate(() => window.__realtimePageMarker)).toBe('position-document');
    expect(mutations).toEqual([]);
  } finally {
    try {
      await context.setOffline(false);
    } finally {
      positionPhase(userId, accountId, positionId, 'cleanup', randomUUID());
    }
  }
});

type MonitoringPhase = 'baseline' | 'transition' | 'recovery' | 'closed' | 'wait-processed' | 'cleanup';
interface MonitoringPhaseResult {
  assessmentId: string | null;
  evaluationEventId: string | null;
  eventIds: string[];
}

function runMonitoringPhase(
  fixture: { userId: string; accountId: string; positionId: string },
  phase: MonitoringPhase,
  eventIds: readonly string[] = [],
): MonitoringPhaseResult | undefined {
  const args = [...composeArgs, 'run', '--rm', '--no-deps',
    '-e', 'REALTIME_E2E_SCENARIO=h04-monitoring',
    '-e', `REALTIME_E2E_USER_ID=${fixture.userId}`,
    '-e', `REALTIME_E2E_ACCOUNT_ID=${fixture.accountId}`,
    '-e', `REALTIME_E2E_POSITION_ID=${fixture.positionId}`,
    '-e', `REALTIME_E2E_PHASE=${phase}`,
    '-e', `REALTIME_E2E_EVENT_IDS=${eventIds.join(',')}`, 'realtime-e2e-driver'];
  const output = execFileSync('docker', args, { cwd: repository, timeout: 120000, encoding: 'utf8', stdio: 'pipe' });
  if (phase === 'wait-processed' || phase === 'cleanup') return undefined;
  return JSON.parse(output) as MonitoringPhaseResult;
}

test('события сопровождения сохраняются после оценки, восстановления связи и закрытия позиции', async ({ page, context }) => {
  test.skip(!enabled, 'Требуется disposable Compose с realtime E2E driver.');
  test.setTimeout(300000);
  await page.addInitScript(() => {
    const Original = window.WebSocket;
    class Tracked extends Original {
      constructor(url: string | URL, protocols?: string | string[]) {
        super(url, protocols);
        if (String(url).includes('/bff/hubs/v1/updates')) window.__realtimeTestSocket = this;
      }
    }
    window.WebSocket = Tracked;
  });

  let ready = 0;
  const evaluationSignals: string[] = [];
  const positionId = randomUUID();
  const accountId = randomUUID();
  const timelinePath = `/bff/me/positions/${positionId}/timeline`;
  const positionPath = `/app/positions/${positionId}`;
  page.on('websocket', (socket) => {
    if (!socket.url().includes('/bff/hubs/v1/updates')) return;
    socket.on('framereceived', ({ payload }) => {
      if (typeof payload !== 'string') return;
      if (payload.includes('bff.realtime.ready')) ready++;
      if (payload.includes('evaluation.updated') && payload.includes(positionId)) evaluationSignals.push(payload);
    });
  });
  // REST истории продолжает работать при недоступном текущем рыночном снимке.
  await page.route(`**/bff/me/positions/${positionId}/market`, (route) => route.fulfill({
    status: 503,
    contentType: 'application/problem+json',
    body: JSON.stringify({ title: 'Данные рынка недоступны', status: 503, code: 'market_data_unavailable' }),
  }));

  await loginThroughLanding(page);
  const userId = await page.evaluate(async () => {
    const session = await (await fetch('/bff/auth/session', { credentials: 'same-origin' })).json() as { user: { userId: string } };
    return session.user.userId;
  });
  const fixture = { userId, positionId, accountId };
  const createdEventIds: string[] = [];
  let scenarioFailure: { error: unknown } | undefined;

  function recordPhase(phase: 'baseline' | 'transition' | 'recovery' | 'closed'): MonitoringPhaseResult {
    const result = runMonitoringPhase(fixture, phase);
    if (!result) throw new Error(`Отсутствует результат фазы H-04: ${phase}.`);
    createdEventIds.push(...result.eventIds);
    return result;
  }

  const timeline = page.getByRole('region', { name: 'История позиции' });
  const monitoringEvents = timeline.getByRole('article').filter({ hasText: 'Событие сопровождения' });
  function nextTimelineRead() {
    return page.waitForResponse((response) =>
      response.request().method() === 'GET'
      && new URL(response.url()).pathname === timelinePath
      && response.ok()
      && new URL(response.url()).searchParams.getAll('type').includes('monitoring'));
  }
  async function assertAssessmentIds(response: Awaited<ReturnType<typeof nextTimelineRead>>, ids: Array<string | null>) {
    const body = await response.json() as { items: Array<{ type: string; monitoring?: { assessmentId: string } }> };
    expect(body.items.filter((item) => item.type === 'monitoring').map((item) => item.monitoring?.assessmentId)).toEqual(ids);
  }

  try {
    const baseline = recordPhase('baseline');
    runMonitoringPhase(fixture, 'wait-processed', baseline.eventIds);
    await page.goto(positionPath);
    await expect.poll(() => page.evaluate(() => window.__realtimeTestSocket?.readyState === WebSocket.OPEN)).toBe(true);
    const baselineRead = nextTimelineRead();
    await page.getByRole('button', { name: 'История позиции' }).click();
    await assertAssessmentIds(await baselineRead, []);
    await expect(monitoringEvents).toHaveCount(0);

    const transitionRead = nextTimelineRead();
    const transition = recordPhase('transition');
    expect(transition.evaluationEventId).toBeTruthy();
    await expect.poll(() => evaluationSignals.some((signal) => signal.includes(transition.evaluationEventId!))).toBe(true);
    await assertAssessmentIds(await transitionRead, [transition.assessmentId]);
    await expect(monitoringEvents).toHaveCount(1);
    await monitoringEvents.first().getByText('Подробности').click();
    await expect(monitoringEvents.first().getByRole('row', { name: /Открытый интерес.*Нейтральное изменение.*Рост/ })).toBeVisible();

    const filter = timeline.getByRole('checkbox', { name: 'События сопровождения' });
    await filter.uncheck();
    await expect(monitoringEvents).toHaveCount(0);
    const selectedRead = nextTimelineRead();
    await filter.check();
    await assertAssessmentIds(await selectedRead, [transition.assessmentId]);
    await expect(monitoringEvents).toHaveCount(1);

    const readyBeforeRecovery = ready;
    await context.setOffline(true);
    await page.evaluate(async () => {
      const socket = window.__realtimeTestSocket;
      if (!socket) throw new Error('Realtime WebSocket отсутствует.');
      if (socket.readyState === WebSocket.CLOSED) return;
      await new Promise<void>((settled) => {
        socket.addEventListener('close', () => settled(), { once: true });
        socket.close();
      });
    });
    expect(await page.evaluate(() => window.__realtimeTestSocket?.readyState === WebSocket.CLOSED)).toBe(true);
    const recovered = recordPhase('recovery');
    if (!recovered.evaluationEventId) throw new Error('Оценка восстановления не создала событие.');
    runMonitoringPhase(fixture, 'wait-processed', [recovered.evaluationEventId]);
    expect(evaluationSignals.some((signal) => signal.includes(recovered.evaluationEventId!))).toBe(false);
    await expect(monitoringEvents).toHaveCount(1);

    const recoveredRead = nextTimelineRead();
    await context.setOffline(false);
    await expect.poll(() => ready, { timeout: 45000 }).toBeGreaterThan(readyBeforeRecovery);
    await assertAssessmentIds(await recoveredRead, [recovered.assessmentId, transition.assessmentId]);
    await expect(monitoringEvents).toHaveCount(2);
    await monitoringEvents.first().getByText('Подробности').click();
    await expect(monitoringEvents.first().getByRole('row', { name: /Открытый интерес.*Рост.*Снижение/ })).toBeVisible();

    const closed = recordPhase('closed');
    runMonitoringPhase(fixture, 'wait-processed', closed.eventIds);
    await page.goto(positionPath);
    const closedRead = nextTimelineRead();
    await page.getByRole('button', { name: 'История позиции' }).click();
    await assertAssessmentIds(await closedRead, [recovered.assessmentId, transition.assessmentId]);
    await expect(timeline.getByRole('heading', { name: 'Позиция закрыта' })).toBeVisible();
    await expect(monitoringEvents).toHaveCount(2);

    runMonitoringPhase(fixture, 'wait-processed', createdEventIds);
  } catch (error) {
    scenarioFailure = { error };
  } finally {
    try {
      await context.setOffline(false);
    } catch (error) {
      scenarioFailure ??= { error };
    }
    try {
      runMonitoringPhase(fixture, 'cleanup', createdEventIds);
    } catch (error) {
      scenarioFailure ??= { error };
      test.info().annotations.push({ type: 'fixture', description: 'Не удалось очистить тестовые данные H-04.' });
    }
  }
  if (scenarioFailure) throw scenarioFailure.error;
});
