import assert from 'node:assert/strict';
import { mkdtemp, rmdir, unlink, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { ESLint } from 'eslint';

const eslint = new ESLint({ cwd: fileURLToPath(new URL('../', import.meta.url)) });
const ruleId = 'architecture/ui-boundary';

async function check(filePath, code, expected = []) {
  const [result] = await eslint.lintText(code, { filePath });
  assert.equal(result.fatalErrorCount, 0, JSON.stringify(result.messages));
  assert.deepEqual(result.messages.filter((message) => message.ruleId === ruleId).map(({messageId}) => messageId),
    expected, JSON.stringify(result.messages));
}

test('компоненты могут использовать UI-библиотеки и локальные UI-модули', async () => {
  await check('src/ui/nested/Badge.tsx', `
    import { Text } from '@mantine/core';
    import { StatusMessage } from '../StatusMessage';
    export type Status = typeof import('../StatusMessage').StatusMessage;
    export const Badge = () => <Text><StatusMessage kind="empty" text="Пусто" /></Text>;
  `);
  await check('src/ui/Badge.tsx', 'export { StatusMessage } from "./StatusMessage.js";');
});

test('unit-тест может импортировать компоненты и использовать vi с локальным путём', async () => {
  await check('src/ui/Badge.test.tsx', `
    import { render } from '@testing-library/react';
    import { expect, test, vi } from 'vitest';
    test('badge', async () => {
      const { StatusMessage } = await vi.importActual<typeof import('./StatusMessage')>('./StatusMessage');
      expect(render(<StatusMessage kind="empty" text="Пусто" />)).toBeDefined();
    });
  `);
});

const invalid = [
  ['импорт API', 'import { api } from "../api/client";', 'dependency'],
  ['импорт auth', 'import { auth } from "../auth/session";', 'dependency'],
  ['импорт realtime', 'import { connect } from "../realtime/autoUpdates";', 'dependency'],
  ['импорт типа', 'import type { Session } from "../auth/session";', 'dependency'],
  ['TypeScript import type', 'type Session = import("../auth/session").Session;', 'dependency'],
  ['реэкспорт', 'export * from "../realtime/autoUpdates";', 'dependency'],
  ['пакет realtime', 'import { HubConnection } from "@microsoft/signalr";', 'dependency'],
  ['пакет тестирования', 'import { expect } from "vitest";', 'dependency'],
  ['импорт unit-теста', 'import "./StatusMessage.test";', 'dependency'],
  ['alias', 'import { api } from "@/api/client";', 'dependency'],
  ['fetch', 'void fetch("/bff/auth/session");', 'network'],
  ['window.fetch', 'void window.fetch("/bff/auth/session");', 'network'],
  ['свойство globalThis', 'void globalThis["fetch"]("/bff/auth/session");', 'network'],
  ['свойство с шаблонным литералом', 'void globalThis[`fetch`]("/bff/auth/session");', 'network'],
  ['деструктуризация', 'const { fetch: request } = self; void request("/bff/auth/session");', 'network'],
  ['sendBeacon', 'navigator.sendBeacon("/bff");', 'network'],
  ['window.navigator.sendBeacon', 'window.navigator.sendBeacon("/bff");', 'network'],
  ['WebSocket', 'new window.WebSocket("/bff");', 'network'],
  ['import()', 'void import("./StatusMessage");', 'dynamic'],
  ['import.meta.glob', 'import.meta.glob("./*.tsx");', 'dynamic'],
  ['require()', 'require("./StatusMessage");', 'dynamic'],
  ['импорт через require', 'import Status = require("./StatusMessage");', 'dynamic'],
  ['inline-отключение', '/* eslint-disable architecture/ui-boundary */\nvoid fetch("/bff");', 'network'],
];

for (const [name, code, reason] of invalid) {
  test(`компонент: ${name}`, async () => check('src/ui/Badge.tsx', code, [reason]));
}

const invalidVitest = [
  ['внешняя цель', 'import { vi } from "vitest"; void vi.importActual("../auth/session");', 'dependency'],
  ['вычисляемый путь', 'import { vi } from "vitest"; const target = "./StatusMessage"; void vi.importMock(target);', 'vitest'],
  ['alias', 'import { vi } from "vitest"; const load = vi.importActual; void load("./StatusMessage");', 'vitest'],
  ['namespace', 'import * as v from "vitest"; void v.vi.importMock("./StatusMessage");', 'vitest'],
  ['экспорт vitest', 'import { vitest } from "vitest"; void vitest.importMock("./StatusMessage");', 'vitest'],
  ['вычисляемое свойство', 'import { vi } from "vitest"; void vi["importMock"]("./StatusMessage");', 'vitest'],
  ['динамический аргумент mock', 'import { vi } from "vitest"; vi.mock(import("./StatusMessage"));', 'both'],
];

for (const [name, code, reason] of invalidVitest) {
  test(`Vitest: ${name}`, async () => {
    await check('src/ui/Badge.test.ts', code, reason === 'both' ? ['vitest', 'dynamic'] : [reason]);
  });
}

test('правило действует только в src/ui/', async () => {
  await check('src/auth/example.ts', 'void fetch("/bff/auth/session");');
});

test('неоднозначная цель с JS-файлом не проходит проверку', async () => {
  const directory = await mkdtemp(fileURLToPath(new URL('../src/ui/fixture-', import.meta.url)));
  const component = path.join(directory, 'Component.tsx');
  const typeScript = path.join(directory, 'View.ts');
  const javaScript = path.join(directory, 'View.js');
  const competing = path.join(directory, 'View.js.ts');
  try {
    await writeFile(typeScript, 'export const View = "typescript";');
    await check(component, 'export { View } from "./View";');
    await check(component, 'export { View } from "./View.js";');
    await writeFile(competing, 'export const View = "competing";');
    await check(component, 'export { View } from "./View.js";', ['dependency']);
    await writeFile(javaScript, 'export const View = "javascript";');
    await check(component, 'export { View } from "./View";', ['dependency']);
    await check(component, 'export { View } from "./View.ts";');
  } finally {
    for (const file of [typeScript, javaScript, competing]) {
      await unlink(file).catch((error) => { if (error.code !== 'ENOENT') throw error; });
    }
    await rmdir(directory);
  }
});

test('package.json может изменить точку входа локального каталога', async () => {
  const directory = await mkdtemp(fileURLToPath(new URL('../src/ui/fixture-', import.meta.url)));
  const caller = fileURLToPath(new URL('../src/ui/Badge.tsx', import.meta.url));
  const specifier = `./${path.basename(directory)}`;
  const index = path.join(directory, 'index.ts');
  const manifest = path.join(directory, 'package.json');
  try {
    await writeFile(index, 'export const View = "typescript";');
    await check(caller, `export { View } from '${specifier}';`);
    await writeFile(manifest, '{"main":"../../outside.js"}');
    await check(caller, `export { View } from '${specifier}';`, ['dependency']);
  } finally {
    for (const file of [index, manifest]) {
      await unlink(file).catch((error) => { if (error.code !== 'ENOENT') throw error; });
    }
    await rmdir(directory);
  }
});
