# Устройство системы

## Обзор

Браузер получает пользовательские данные через BFF. API проверяет идентичность и ограничивает выборку владельцем. Биржа — внешний источник данных. [Карта кода](../codebase-map.md) дополняет этот путь для остальных подсистем.

## Компоненты, интерфейсы и зависимости

Пути серверных проектов ниже относительны [backend/src](../../backend/src). Это проекты .NET. Направление вызова не означает разрешения добавить обратную ссылку между сборками.

| ID и код | Вход → выход | Допустимая связь и граница |
|---|---|---|
| UI · [React/TypeScript](../../frontend/intelligence-trade-web/src/portfolio/portfolioApi.ts) | listPositions с фильтрами → PositionPage | GET /bff/me/positions. Не передавать биржевые ключи в браузер |
| BFF · [PositionEndpoints](../../backend/src/Intelligence.TradeSystem.Bff/Endpoints/PositionEndpoints.cs) | Сессия и параметры → HTTP-ответ | [PositionsApiClient](../../backend/src/Intelligence.TradeSystem.Bff/Api/PositionsApiClient.cs) вызывает API только по разрешённому маршруту и параметрам. Не строить произвольный прокси |
| ID · [Identity](../../backend/src/Intelligence.TradeSystem.Identity) | Вход через OIDC → авторизация Code + PKCE | Подписание токенов. Клиент не определяет владельца |
| API · [PositionsController](../../backend/src/Intelligence.TradeSystem.Api/Controllers/PositionsController.cs) | GET api/v1/positions → [контракты v1](../../backend/src/Intelligence.TradeSystem.Api/Contracts/V1/Positions) | Проверка JWT и вызов прикладного слоя. Не обходить авторизацию |
| APP · [Application](../../backend/src/Intelligence.TradeSystem.Application) | Команда или запрос → результат сценария | [Domain](../../backend/src/Intelligence.TradeSystem.Domain) и абстракции. Домен не зависит от HTTP и БД |
| DB · [Infrastructure](../../backend/src/Intelligence.TradeSystem.Infrastructure) | Реализации портов → чтение и запись PostgreSQL | Ограничение владельцем, без прямого доступа UI |
| EX · [Bybit](../../backend/src/Intelligence.TradeSystem.Exchanges/Bybit) | Чтение внешнего аккаунта → данные синхронизации | Через границу адаптера. Запись ордеров вне сценария |

## Данные и потоки

1. UI → BFF → API → APP → DB. Данные позиций принадлежат пользователю, доступ ограничен его идентичностью. При отказе авторизации не возвращать чужие данные. При недоступности API отличать ошибку от успешного пустого списка.
2. При синхронизации APP через адаптер EX читает биржу и через порты DB сохраняет данные. Учетные данные хранятся зашифрованными, ключи защиты вне БД. Сбой чтения не доказывает отсутствие позиции.

## Архитектурные решения

Сверь [архитектуру и ограничения](../../ROADMAP.md), [клиент](../frontend-architecture.md), [правила слоёв](../../backend/src/AGENTS.md) и [безопасность сессии](../testing/https-session-security.md). OpenClaw в этот поток не входит.
