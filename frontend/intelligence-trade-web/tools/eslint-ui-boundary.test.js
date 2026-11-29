import assert from 'node:assert/strict';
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
  ['деструктуризация', 'const { fetch: request } = self; void request("/bff/auth/session");', 'network'],
  ['sendBeacon', 'navigator.sendBeacon("/bff");', 'network'],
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
