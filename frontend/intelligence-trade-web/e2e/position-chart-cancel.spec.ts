import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import react from '@vitejs/plugin-react';
import { build, normalizePath } from 'vite';
import { formatChartPrice } from '../src/position/chartPriceFormat';
import type { ChartReading } from './fixtures/position-chart/chart-probe';

const fixtureUrl = 'http://position-chart.test/';
const frontend = fileURLToPath(new URL('../', import.meta.url));
const chartPath = normalizePath(fileURLToPath(new URL('../src/position/PositionChart.tsx', import.meta.url)));
const entryPath = fileURLToPath(new URL('./fixtures/position-chart/entry.jsx', import.meta.url));
const probePath = fileURLToPath(new URL('./fixtures/position-chart/chart-probe.ts', import.meta.url));

async function buildFixture() {
  const result = await build({
    configFile: false,
    root: frontend,
    plugins: [react(), {
      name: 'position-chart-probe',
      enforce: 'pre',
      resolveId(id, importer) {
        if (id === 'lightweight-charts' && importer && normalizePath(importer) === chartPath) {
          return probePath;
        }
      },
    }],
    build: {
      write: false,
      minify: false,
      rolldownOptions: { input: entryPath, output: { codeSplitting: false } },
    },
  });
  const [output] = Array.isArray(result) ? result : [result];
  if (!output || !('output' in output)) throw new Error('Ожидался собранный браузерный модуль графика.');
  const [script] = output.output;
  if (output.output.length !== 1 || script?.type !== 'chunk' || script.imports.length !== 0) {
    throw new Error('Фикстура графика должна собираться в один самостоятельный JS-модуль.');
  }
  return script.code;
}

async function openChart(page: Page, script: string, preview = false) {
  const url = preview ? fixtureUrl + '?preview' : fixtureUrl;
  await page.route(url, (route) => route.fulfill({
    contentType: 'text/html',
    body: '<!doctype html><html lang="ru"><meta charset="utf-8"><title>Проверка графика</title>' +
      '<style>body{font:14px sans-serif}.position-chart{width:900px;height:360px}[data-chart-fullscreen] .position-chart{width:100%;height:520px}[data-chart-fullscreen=fallback]{position:fixed;inset:0}</style>' +
      '<div id="root"></div><script type="module" src="/chart.js"></script></html>',
  }));
  await page.route(`${fixtureUrl}chart.js`, (route) => route.fulfill({ contentType: 'text/javascript', body: script }));
  await page.goto(url);
  if (!preview) await page.getByText('Вид графика', { exact: true }).click();
  await expect.poll(async () => (await readChart(page))?.logical ?? null).not.toBeNull();
  const initial = await appliedChart(page);
  if (preview) await page.getByRole('group', { name: 'График позиции' }).press('+');
  else await page.getByRole('button', { name: 'Увеличить масштаб времени' }).click();
  await expect.poll(async () => (await appliedChart(page)).time).not.toEqual(initial.time);
  const before = await appliedChart(page);
  await expectStatus(page, before);
  const undo = page.getByRole('button', { name: 'Отменить изменение вида' });
  return { before, undo };
}

function readChart(page: Page): Promise<ChartReading | null> {
  return page.evaluate(() => window.readPositionChart?.() ?? null);
}

async function appliedChart(page: Page) {
  const chart = await readChart(page);
  if (!chart?.logical || !chart.time || !chart.price || typeof chart.time.from !== 'number' || typeof chart.time.to !== 'number') {
    throw new Error('Фактический диапазон графика ещё недоступен.');
  }
  return { ...chart, logical: chart.logical, price: chart.price, time: { from: chart.time.from, to: chart.time.to } };
}

type AppliedChart = Awaited<ReturnType<typeof appliedChart>>;

async function expectRestored(page: Page, before: AppliedChart) {
  await expect.poll(() => appliedChart(page)).toEqual({
    time: before.time,
    logical: { from: expect.closeTo(before.logical.from, 7), to: expect.closeTo(before.logical.to, 7) },
    price: { from: expect.closeTo(before.price.from, 7), to: expect.closeTo(before.price.to, 7) },
    auto: before.auto,
  });
  await expectStatus(page, await appliedChart(page));
}

async function expectStatus(page: Page, chart: AppliedChart) {
  const utc = new Intl.DateTimeFormat('ru-RU', { dateStyle: 'short', timeStyle: 'short', timeZone: 'UTC' });
  const dates = `${utc.format(chart.time.from * 1000)} — ${utc.format(chart.time.to * 1000)} UTC`;
  const prices = `Цены ${formatChartPrice(chart.price.from)} — ${formatChartPrice(chart.price.to)}.`;
  await expect(page.getByRole('status')).toHaveText(
    `${dates}. ${prices} Автомасштаб цен ${chart.auto ? 'включён' : 'выключен'}.`,
  );
}

async function pinchOn(page: Page) {
  const cdp = await page.context().newCDPSession(page);
  await cdp.send('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 2 });
  const canvas = page.locator('.position-chart canvas').first();
  await canvas.scrollIntoViewIfNeeded();
  const bounds = (await canvas.boundingBox())!;
  const x = Math.round(bounds.x + bounds.width / 2);
  const y = Math.round(bounds.y + bounds.height / 2);
  const points = (distance: number) => [{ id: 1, x: x - distance, y }, { id: 2, x: x + distance, y }];

  return async (before: AppliedChart, type: 'touchCancel' | 'touchEnd') => {
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: points(30) });
    for (const distance of [45, 60, 85, 110]) {
      await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: points(distance) });
    }
    await expect.poll(async () => (await appliedChart(page)).time).not.toEqual(before.time);
    const during = await appliedChart(page);
    await cdp.send('Input.dispatchTouchEvent', { type, touchPoints: [] });
    return during;
  };
}

test.describe('Отмена масштаба графика', () => {
  test.skip(({ browserName }) => browserName !== 'chromium', 'Два касания передаются через Chromium CDP');
  let script: string;

  test.beforeAll(async () => {
    script = await buildFixture();
  });

  test('touchCancel восстанавливает фактический диапазон и статус без записи Undo', async ({ page }) => {
    const { before, undo } = await openChart(page, script);
    const pinch = await pinchOn(page);

    expect(before.auto).toBe(true);
    await expect(undo).toBeDisabled();
    await pinch(before, 'touchCancel');
    await expectRestored(page, before);
    await expect(undo).toBeDisabled();
  });

  test('touchEnd создаёт Undo, а touchCancel сохраняет его и ручные границы цен', async ({ page }) => {
    const { undo } = await openChart(page, script);
    await page.getByLabel('Минимальная цена').fill('59000');
    await page.getByLabel('Максимальная цена').fill('62000');
    await page.getByRole('button', { name: 'Установить диапазон цен' }).click();
    await expect.poll(async () => (await appliedChart(page)).auto).toBe(false);
    const original = await appliedChart(page);
    expect(original.price).toEqual({ from: 59000, to: 62000 });
    await expectStatus(page, original);

    const pinch = await pinchOn(page);
    const changed = await pinch(original, 'touchEnd');
    await expect(undo).toBeEnabled();
    await expectRestored(page, changed);

    await pinch(changed, 'touchCancel');
    await expectRestored(page, changed);
    await expect(undo).toBeEnabled();
    await undo.click();
    await expectRestored(page, original);
    await expect(undo).toBeDisabled();
  });
  for (const all of [false, true]) {
    test(`отмена touch-жеста сохраняет обе шкалы и режим уровней (${all})`, async ({ page }) => {
      await openChart(page, script, true);
      if (all) {
        await page.getByRole('button', { name: 'Действия графика' }).click();
        await page.getByRole('menuitem', { name: 'Показать все уровни' }).click();
        await expect.poll(async () => (await appliedChart(page)).price.to).toBeGreaterThan(139);
      }
      const before = await appliedChart(page);
      const pinch = await pinchOn(page);
      await pinch(before, 'touchCancel');
      await expectRestored(page, before);
      await expect(page.getByRole('button', { name: 'Отменить изменение вида' })).toHaveCount(0);
      await page.getByRole('button', { name: 'Действия графика' }).click();
      await expect(page.getByRole('menuitem', { name: all ? 'Вернуться к свечам' : 'Показать все уровни' })).toBeVisible();
    });
  }

  test('режим XRP SHORT масштабирует по свечам, включает далёкие уровни и обрабатывает wheel и сброс', async ({ page }) => {
    await openChart(page, script, true);
    const chart = page.getByRole('group', { name: 'График позиции' });
    await chart.scrollIntoViewIfNeeded();
    const before = await appliedChart(page);
    expect(before.price.to).toBeLessThan(1);
    expect(before.price.from).toBeGreaterThan(.90);
    expect(before.price.to - before.price.from).toBeLessThan(.06);
    const legend = await page.getByRole('group', { name: 'Ценовые уровни' }).innerText();
    const bounds = (await chart.boundingBox())!;
    const plot = { x: bounds.width / 2, y: 100 };
    const axis = { x: bounds.width - 8, y: 100 };
    const menu = page.getByRole('button', { name: 'Действия графика' });
    await menu.click();
    await page.getByRole('menuitem', { name: 'Показать все уровни' }).click();
    await expect.poll(async () => (await appliedChart(page)).price.to).toBeGreaterThan(139);
    await expect.poll(async () => (await appliedChart(page)).price.from).toBeLessThan(.18);
    await chart.dblclick({ position: plot });
    await menu.click();
    const back = page.getByRole('menuitem', { name: 'Вернуться к свечам' });
    await expect(back).toBeVisible();
    await back.press('Escape');
    await chart.dblclick({ position: axis });
    await expect.poll(async () => (await appliedChart(page)).price.to).toBeLessThan(1);
    expect(await page.getByRole('group', { name: 'Ценовые уровни' }).innerText()).toBe(legend);

    const current = await appliedChart(page);
    const handled = await chart.evaluate((element, point) => {
      const rect = element.getBoundingClientRect();
      return [false, true].map(metaKey => {
        const event = new WheelEvent('wheel', { deltaY: -100, clientX: rect.x + point.x,
          clientY: rect.y + point.y, bubbles: true, cancelable: true, ctrlKey: !metaKey, metaKey });
        element.dispatchEvent(event);
        return event.defaultPrevented;
      });
    }, plot);
    expect(handled).toEqual([false, false]);
    expect((await appliedChart(page)).time).toEqual(current.time);
    await page.mouse.move(bounds.x + plot.x, bounds.y + plot.y);
    await page.mouse.wheel(0, -100);
    await expect.poll(async () => (await appliedChart(page)).time).not.toEqual(current.time);
    const pointer = { x: bounds.x + axis.x, y: bounds.y + axis.y };
    const price = (await appliedChart(page)).price;
    await page.mouse.move(pointer.x, pointer.y);
    await page.mouse.down();
    await page.mouse.move(pointer.x, pointer.y + 55, { steps: 6 });
    await page.mouse.up();
    await expect.poll(async () => (await appliedChart(page)).price).not.toEqual(price);
    await chart.press('0');
    await expect.poll(async () => (await appliedChart(page)).auto).toBe(true);
  });
  test('полноэкранный режим сохраняет фактические диапазоны и ручные изменения внутри него', async ({ page }) => {
    await openChart(page, script, true);
    const chart = page.getByRole('group', { name: 'График позиции' });
    await chart.press('ArrowUp');
    await expect.poll(async () => (await appliedChart(page)).auto).toBe(false);
    const manual = await appliedChart(page);
    await page.getByRole('button', { name: 'На весь экран' }).click();
    const exit = page.getByRole('button', { name: 'Выйти из полного экрана' });
    await expect(exit).toBeFocused();
    await expectRestored(page, manual);
    await chart.press('ArrowUp');
    await expect.poll(async () => (await appliedChart(page)).price).not.toEqual(manual.price);
    const changed = await appliedChart(page);
    await exit.click();
    await expect(page.getByRole('button', { name: 'На весь экран' })).toBeFocused();
    await expectRestored(page, changed);
  });
});
