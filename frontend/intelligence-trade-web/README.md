# Intelligence Trade Web

React Web-клиент `Intelligence.TradeSystem` — основной адаптивный браузерный интерфейс сопровождения открытых позиций. Клиент отображает состояние, полученное от backend, и не содержит бизнес-логики.

В текущей реализации: вход и browser session через BFF, адаптивная оболочка, управление read-only подключениями Bybit, обзор выбранного подключения — сводка портфеля, текущие и закрытые позиции с фильтрами и ручная синхронизация — и страница позиции `/app/positions/:id`: параметры позиции, свечной график с уровнями, рыночный контекст, последняя оценка с рекомендацией, переоценка по явной команде пользователя и история позиции — изменения позиции, оценки и рекомендации с фильтром типов, продолжением и ручным обновлением. Browser realtime через BFF перечитывает REST после событий и переподключения; фактическая свежесть и производная рыночная оценка показываются отдельно. Статус этапов определяет [ROADMAP](../../ROADMAP.md).

На вкладке «Рынок» встроенной карточки Funding Rate виден над графиком. Кнопка рядом с таймфреймами разворачивает график. Графиком можно управлять мышью, тачпадом и клавиатурой. В меню «Действия графика» можно включить все ценовые уровни в масштаб или вернуться к масштабу по свечам. Семантические таблицы свечей и ценовых уровней доступны на отдельной странице позиции. Перед истечением BFF-сессии клиент показывает предупреждение и позволяет явно продлить сессию. Паузу автообновления можно включить в текущей вкладке: reconnect и REST recovery продолжаются, а свежий снимок применяется после возобновления. Статус проверки WCAG приведён в [аудите G-08](../../docs/testing/g08-acceptance-audit.md).

## Stack

- React 19, TypeScript, Vite, React Router и официальный SignalR client;
- npm с `package-lock.json`; Node.js 24 (`.nvmrc`);
- Vitest и Testing Library для unit/component tests, Playwright для browser E2E;
- [Mantine](https://mantine.dev) (`@mantine/core`, `@mantine/hooks`) как UI kit с принудительной тёмной схемой, плюс собственный CSS;
- [TradingView Lightweight Charts](https://github.com/tradingview/lightweight-charts) (Apache-2.0) для свечного графика позиции, без React wrapper.

## Структура

| Путь | Назначение |
| --- | --- |
| `src/app` | composition и routing |
| `src/auth` | browser session и вход/выход через BFF |
| `src/connections` | подключения биржевых аккаунтов |
| `src/portfolio` | обзор портфеля и позиций |
| `src/position` | страница отдельной позиции: график, рыночный контекст, оценка и рекомендация |
| `src/realtime` и `src/freshness` | transport, REST invalidation и отображение признаков G-06 |
| `src/layout` | оболочка приложения |
| `src/pages` | route-level страницы |
| `src/styles` | design tokens и общие стили |
| `src/test` | инфраструктура unit tests |
| `e2e` | browser E2E |
| `nginx` | конфигурация production frontend service |

Ответственность областей, модель состояния и правила расширения описаны в [архитектуре Web-клиента](../../docs/frontend-architecture.md).

## Тема и обзор

Тёмная тема основана на общих токенах в `src/styles/tokens.css` и конфигурации Mantine в `src/styles/theme.ts`. Используй их для новых компонентов. Страница входа Identity применяет согласованные значения через собственный локальный stylesheet и собирается независимо.

Обзор использует верхнюю навигацию, компактную сводку и карточку позиции. Во встроенной карточке открытой позиции доступны «Сводка», «Рынок» со свечным графиком и «История» с раскрываемыми событиями. Иконка оценки находится в шапке, рекомендация отображается над вкладками. Прямой маршрут показывает полную страницу позиции.

## Граница с backend

```text
Browser → relative /bff/** → frontend service (тот же origin) → BFF → API
```

Клиент обращается только к relative `/bff/**`; tokens в JavaScript не попадают. Точный контракт — [Web BFF contract](../../docs/web-bff-contract.md), пользовательский API — [API v1 conventions](../../docs/api-v1-conventions.md).

## Команды

```bash
npm ci
npm run typecheck
npm run lint
npm run test:unit
npm run build
```

`npm run test:e2e` выполняется против запущенного полного Compose stack; требования, переменные окружения и запуск описаны в [руководстве по локальной разработке](../../docs/local-development.md).

Для браузерных проверок устанавливаются Chromium и WebKit командой `npx playwright install chromium webkit`; проект `mobile-webkit` использует профиль iPhone 13. Подтверждение применимых критериев WCAG фиксируется в [матрице G-08](../../docs/testing/g08-wcag22-aa-matrix.md).

## Правила для coding agents

Долговечные правила frontend и routing на специализированные skills — в [AGENTS.md](AGENTS.md).
