# Запуск и проверка

## Среда

Версию SDK и политику выбора определяет [global.json](../../global.json). Выполняй только применимые проверки. Фиксируй рабочий каталог, команду, версию, результат, пропуски и ссылку на журнал. Пропущенная проверка не доказывает работоспособность функции.

Backend использует .NET 11, клиент — Node 24 и [npm scripts](../../frontend/intelligence-trade-web/package.json). Для интеграционных и браузерных проверок сверить Docker, PostgreSQL и зависимости по [локальному запуску](../../README.md#локальная-разработка) и [workflow](../../.github/workflows/build.yml).

## Подготовка и запуск

Для локального стенда после подготовки конфигурации по README перейди из корня в [backend](../../backend/compose.yaml). Из каталога `backend` выполни `docker compose up --build -d`, затем `docker compose ps -a`. Сверить состояние сервисов и завершение одноразовых задач по инструкции запуска. Только для собственного временного проекта после проверки из того же каталога `backend` выполни `docker compose down` без удаления томов. Общий стенд не перезапускать.

## Проверки и приёмка

| ID и условие | Каталог и порядок | Ожидание и доказательство |
|---|---|---|
| I1 · API, APP, BFF, DB, EX, ID при изменениях backend | [backend/src](../../backend/src/AGENTS.md). `dotnet restore Intelligence.TradeSystem.slnx`, затем `dotnet build Intelligence.TradeSystem.slnx --configuration Release --no-restore` и `dotnet test Intelligence.TradeSystem.slnx --configuration Release --no-build` | Сборка и применимые наборы успешны в журнале. Отдельно сверить доступность контейнеров и пропуски |
| I2 · UI при изменениях клиента | [frontend/intelligence-trade-web](../../frontend/intelligence-trade-web/AGENTS.md). `npm ci`, затем `npm run typecheck`, `npm run lint`, `npm run test:unit`, `npm run build` | Коды выхода 0, результаты Vitest и сборки. Пустой набор не заменяет требуемый сценарий |
| I3 · UI → BFF → API при сквозном изменении | В каталоге I2 после подготовки изолированной среды и браузеров по [Build and Test](../../.github/workflows/build.yml) запустить `npm run test:e2e` против работающего Compose через публичный origin сервиса frontend | В отчёте сверить проект браузера, тест, трассу сбоя и фактическую версию. При тайм-ауте не засчитывать прогон |
| I4 · проверка основания PR | Корень, Python 3, `python -B .github/scripts/test-check-pr-approved-plan.py` | Итог OK. Тестовые данные не заменяют проверку реального PR в CI |

## Особый доступ

Для локальных тестов используй изолированные данные. Доступ к аккаунту или общим службам не следует из права менять код. Публикуй обезличенные результаты без cookies, токенов, секретов и приватных позиций. Сверь [границы сессии](../testing/https-session-security.md) и [поставку](delivery.md).
