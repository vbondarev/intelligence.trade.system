# Дорожная карта разработки Intelligence.TradeSystem

## Как читать этапы

[Проект](docs/development/project.md) · [Компоненты](docs/development/architecture.md) · [Проверки](docs/development/verification.md) · [Поставка](docs/development/delivery.md). Для выбранного ID сверяй границы с Issue и связанными планом и PR. При незавершённой приёмке сохраняй статус и указывай остаток. Изменение навигации Dev Flow не меняет продуктовую готовность.

Исходи из цели продукта и очереди раздела 6. Для клиентского контура G-08 и G-09 опирайся на реализованные сценарии G-01–G-07 и доступность API. Приёмка остаётся частичной. Сверь [аудит](docs/testing/g08-acceptance-audit.md), [ручной протокол](docs/testing/g08-manual-wcag-protocol.md) и [проверку сессии](docs/testing/g09-session-expiry-nvda.md) с критериями раздела 5. Следующий шаг — подтвердить оставшиеся пользовательские сценарии. Слияние документации не заменяет эти проверки.

Версия документа: 3.88
Дата актуализации: 8 декабря 2026 года
Проверенная база перед G-06 / PR-5: `develop` @ `c7f4d544dd59beed487b2cdaaf61352bf2da0442` (слияние PR #219). G-06 / PR-3, связанные follow-up и PR-4 уже вошли в `develop`; PR-5 реализован в Issue #202 / PR #220.
Последнее подтверждённое изменение базовой ветки перед PR-5 — завершение PR #219. История предыдущих PR и проверенных SHA сохраняется в журнале изменений.
База подготовки G-06 / PR-6: `develop` @ `e1efcd11b23732db4416339d07665cc2f62a2822`; завершающий PR — [#221](https://github.com/vbondarev/intelligence.trade.system/pull/221).
ROADMAP в ветке PR #221 подготовлен как целевое состояние после успешного merge и не подтверждает сам факт слияния; указанная база PR-6 не является будущим merge commit.
Проверенная база G-07 / PR #224: `develop` @ `4353b70ac0f4057ea27e6288ac3270496deb0f7b`. Реализация G-07 по Issue #223 завершена и принята к слиянию 12 ноября 2026 года: независимый Re-review завершился без подтверждённых блокеров, exact-head CI [#43094745697](https://github.com/vbondarev/intelligence.trade.system/actions/runs/43094745697) (attempt 3) — SUCCESS на `0a5b0d509af1a1e14c3a349367392c41da9d022e`. PR #224 слит в `develop` 12 ноября 2026 года коммитом `a870c5baa28d60b589933f3cf5410fca5601670b`, Issue #223 закрыт.
Проверенная база G-08 / [PR #227](https://github.com/vbondarev/intelligence.trade.system/pull/227): `develop` @ `a870c5baa28d60b589933f3cf5410fca5601670b`. PR #227 слит в `develop` 21 ноября 2026 года коммитом `822d6b9a213ffa54a8f022d96489e0aa074e3f37`.
Проверенная база [PR #232](https://github.com/vbondarev/intelligence.trade.system/pull/232) — `develop` @ `743ea5ea29266eb493927b0be5a3fa66064555a8`. Запись о клавиатурной пагинации описывает целевое состояние после успешного слияния #232.
Целевое состояние после успешного слияния поставки [Issue #346](https://github.com/vbondarev/intelligence.trade.system/issues/346) в `develop` — этап **H — непрерывное интеллектуальное сопровождение** завершён. Следующий пункт основной очереди разработки — I-01. Приёмка G-08 и G-09 идёт по своим условиям.

**G — основной Web-клиент и realtime-контур.** G-01–G-07 завершены. Приёмка **G-08** продолжается. Базовая дизайн-система и единая обработка ошибок **G-09** реализованы. Issue [#228](https://github.com/vbondarev/intelligence.trade.system/issues/228) закрыта. Остаток AC‑07 отслеживается в [#230](https://github.com/vbondarev/intelligence.trade.system/issues/230). Приёмка G‑09 остаётся открытой. Этап G остаётся в работе до завершения G-08 и G-09. **AC-12: `DEFERRED / NOT_VERIFIED` → [Issue #222](https://github.com/vbondarev/intelligence.trade.system/issues/222); реальный SLO p95 ≤ 5 секунд не подтверждён.**

Проверенная база G-09 — `develop` @ `822d6b9a213ffa54a8f022d96489e0aa074e3f37` ([PR #227](https://github.com/vbondarev/intelligence.trade.system/pull/227)).
Статус документа: **основная и единственная актуальная дорожная карта проекта**

## 1. Цель продукта

Долгосрочная цель Intelligence.TradeSystem зафиксирована в [Product Vision](docs/product/vision.md): единая интеллектуальная торговая среда, которая видит рынок, знает портфель пользователя, сопровождает сделки, объясняет происходящее, учится на истории пользователя, помогает исследовать рынок и постепенно автоматизирует рутинные действия.

Текущий ROADMAP намеренно реализует первую основную продуктовую вертикаль — помощника по сопровождению уже открытых сделок — и создаёт безопасный фундамент для дальнейшего развития. Будущие продуктовые направления и уровень их зрелости фиксируются отдельно в [Capability Map](docs/product/capability-map.md) и не меняют последовательность ROADMAP без отдельного human decision.

В рамках текущей вертикали система должна:

- подключать биржевые аккаунты пользователей только для чтения;
- синхронизировать баланс, открытые позиции и состояние портфеля и в целевом MVP поддерживать их актуальное фактическое состояние без обязательной ручной синхронизации;
- оценивать каждую позицию с учётом рынка, риска и портфеля;
- формировать проверяемые рекомендации: удерживать, защитить прибыль, сократить, закрыть, перенести стоп или частично зафиксировать прибыль;
- объяснять причины рекомендаций понятным языком;
- показывать одинаковое состояние и одинаковые решения во всех клиентах;
- сохранять историю изменений позиции, оценок и рекомендаций.

## 2. Неизменные архитектурные решения

1. Backend — единый источник бизнес-истины для React, Telegram и будущих клиентов.
2. Биржа — внешний источник фактического состояния счёта и позиций.
3. React — основной адаптивный веб-интерфейс.
4. REST используется для начальной загрузки и команд, SignalR — для последующих обновлений.
5. Telegram используется для важных уведомлений, а не как основной интерфейс управления.
6. Внешний агентный контур, включая OpenClaw, получает только подготовленные данные через версионированные контракты backend и не обращается напрямую к Bybit или базе данных.
7. Детерминированное ядро формирует оценку и действие; ИИ только объясняет готовое решение.
8. Схема `llm-payload` версии `1.0` сохраняется для изолированного публичного сценария BTC Daily Check до отдельного решения о его миграции.
9. Автоматическое открытие, усреднение и закрытие сделок не входят в первый MVP.
10. `Intelligence.TradeSystem.Api` — client-agnostic resource server: один business API `/api/v1/*` используется Web, mobile, desktop, CLI и будущими клиентами.
11. Для защищённого API приняты OAuth 2.0 / OpenID Connect, Bearer access tokens и signed JWT как целевой формат access token первого MVP; browser cookie допускается только на BFF boundary.
12. Authorization Server реализован как отдельный ASP.NET Core Identity + OpenIddict host; `Api` использует JwtBearer discovery/JWKS. User isolation C-06 реализована на Application/Infrastructure boundary.
13. User-delegated `sub` сопоставляется со стабильным Domain `UserId`; machine principal не является Domain user.
14. Политика рекомендаций использует внешнюю версионируемую конфигурацию: пороги, лимиты, коэффициенты, временные параметры и другие настраиваемые значения загружаются через типизированный и валидируемый `PolicyDefinition`. Критические safety-инварианты остаются в C# и не могут быть отключены конфигурацией. Архитектура допускает последующий переход к более декларативным правилам и Rule Engine без переработки доменной оценки позиции.
15. Пользовательский API моделирует пользовательские сценарии, а не один в один внутренние доменные агрегаты. Текущая оценка и рекомендация позиции публикуются как единый согласованный `evaluation` read model; внутренние `PositionAssessment` и `Recommendation` сохраняют независимые доменные и persistence lifecycle.
16. `PortfolioState` первого MVP относится к одному биржевому аккаунту. Поэтому пользовательский portfolio API является account-scoped; общий cross-account `/api/v1/portfolio` не вводится до появления отдельной межаккаунтной portfolio analytics.
17. Синхронизация биржевого аккаунта и оценка позиции — разные операции. `sync` обновляет приватное состояние аккаунта, баланса и позиций из биржи; `evaluation` использует сохранённое состояние позиции/портфеля и актуальный публичный рыночный контекст для расчёта assessment и recommendation. Evaluation не скрывает stale/partial private state автоматическим sync и обязана сохранять safety semantics этапа E.
18. SignalR является каналом user-scoped уведомления об изменении состояния, а не вторым источником полной бизнес-истины. После события или восстановления соединения клиент перечитывает актуальный resource через REST. Нативные/token-клиенты предъявляют Bearer access token непосредственно API; browser-клиент не получает access token в JavaScript и подключается к realtime через browser-specific BFF integration поверх той же пользовательской identity.
19. Публичный market-analysis API и `llm-payload` 1.0 остаются отдельным публичным сценарием для рыночного анализа и BTC Daily Check. Legacy-совместимость относится прежде всего к `POST /api/market-analysis/snapshot`; новый React-клиент получает пользовательский рыночный контекст и свечи через position-scoped `/api/v1/*` endpoints и не зависит от market-analysis API.
20. Один `ExchangeAccountId` на всём lifecycle соответствует одному provider-side биржевому аккаунту, и наоборот: в области пользователя `UserId + ExchangeId + ProviderIdentity` соответствует не более чем одному `ExchangeAccountId`, включая `Disabled`-подключения. Provider identity является обязательным внутренним инвариантом account, для Bybit определяется по стабильному `userID`, сохраняется при connect и не меняется при verify/rotation; credentials другого provider account/subaccount отклоняются без перепривязки истории. Разные provider-side аккаунты одной биржи (master account и subaccounts) остаются отдельными подключениями; повторный connect активного подключения отклоняется, а `Disabled`-подключение восстанавливается с прежним `ExchangeAccountId` только после успешной verification новых credentials.
21. Realtime-наблюдение биржи является server-side ingress и снижает задержку получения фактического состояния, но не заменяет полную REST-синхронизацию: она остаётся authoritative reconciliation для начального состояния, восстановления после разрыва наблюдения, контрольной сверки и ручного recovery. Факты приватного состояния биржевого аккаунта отделяются от market-derived valuation, и не предполагается, что любое изменение PnL сопровождается private account event. Принятые изменения используют существующие application events, transactional outbox и SignalR invalidation; фактическое обновление не запускает скрытую evaluation. Решение зафиксировано в [ADR-0006](docs/adr/0006-bybit-realtime-observation-and-reconciliation.md) и дополняет, а не заменяет решения 17 и 18.

## 3. Обозначения статуса

- ✅ Завершено — критерии этапа реализованы в `develop` и защищены соответствующими тестами; это не означает автоматическую реализацию пользовательского интерфейса или runtime-trigger, если они явно отнесены к последующим этапам.
- 🚧 Текущий этап — следующий этап, на котором сосредоточена разработка.
- 🟡 Частично — есть архитектурная заготовка или часть сценария, но пользовательская возможность ещё не завершена.
- ⬜ Не начато — значимой реализации в проверенной ветке нет.
- 🔵 Вне первого MVP — осознанно отложено до проверки рекомендательного режима.

### Сводный прогресс

| Этап | Содержание | Статус |
|---|---|---|
| A | Архитектурный фундамент | ✅ Завершён |
| B | Бизнес-домен аккаунта, позиции, оценки и рекомендации | ✅ Завершён |
| C | Хранение, безопасность и пользователи | ✅ Завершён |
| D | Подключение Bybit и синхронизация | ✅ Завершён |
| E | Оценка позиции и рекомендации | ✅ Завершён |
| F | Пользовательский API и SignalR | ✅ Завершён |
| G | Web-клиент и realtime-контур | 🚧 Приёмка G-08 и G-09 |
| H | Непрерывное интеллектуальное сопровождение | 🚧 Текущий этап |
| I | Telegram-уведомления и объяснения | 🟡 Есть отдельный BTC Daily Check |
| J | Проверка качества рекомендаций | ⬜ Не начат |
| K | Переосмысление OpenClaw и расширенный ИИ-анализ | 🔵 Вне первого MVP |
| L | Эксплуатационная готовность | 🟡 Есть базовые OpenTelemetry, CI quality gates и адреса проверки состояния |
| M | Расширение продукта | 🔵 Вне первого MVP |
| N | Контролируемое исполнение | 🔵 Вне первого MVP |

### Техническая подготовка перед этапом D

- **Tech-01** ✅ (PR #69): приватный exchange boundary использует явные result-контракты без exception-driven API.
- **Tech-02** ✅ (PR #71): единый `ProblemDetails` contract, центральный `IExceptionHandler` и безопасное mapping exception → HTTP.
- **Tech-03** ✅ (PR #73): структурированное логирование, прикладная телеметрия и контролируемая устойчивость внешних вызовов.

### Техническая подготовка перед этапом E

- **Tech-E01** ✅ (PR #91): нормализованы общие и backend-инструкции для coding agents; `openclaw/**` зафиксирован как отдельная замороженная область до этапа K.
- **Tech-E02** ✅ (PR #91): внешний набор Agent Skills сокращён до конкретных project-scoped skills, перенесён в общий для Codex и Copilot каталог `.agents/skills` и снабжён фиксированным происхождением upstream-копий.
- **Tech-E03** ✅ (PR #91): project-owned XML-документация C# переведена на русский язык без изменения поведения кода и машинных контрактов.
- **Tech-E04** ✅ (PR #91): ROADMAP и связанная проектная документация сверены с фактическим состоянием после Stage D; устранены устаревшие формулировки перед E-01.

### Техническая подготовка перед этапом F

- **Tech-F01** ✅ (Issue #104 / PR #105): `RecommendationService` больше не допускает fail-late конфигурацию persistence; обязательные repository/transaction dependencies задаются через конструктор, а сервис регистрируется только вместе с persistence.
- **Tech-F02** ✅ (PR #105): .NET SDK зафиксирован через `global.json`, Docker SDK/runtime images приведены к фиксированным версиям.
- **Tech-F03** ✅ (PR #105): CI запускается на pull request и push в `develop`/`main`, добавлены aggregate line coverage gate с порогом 92% и проверка direct/transitive NuGet vulnerabilities.
- **Tech-F04** ✅ (PR #105): coverage aggregator различает production assembly/source file/line, дедуплицирует одну production source line между несколькими test projects и защищён regression tests.

### Техническая подготовка перед этапом G

- **Tech-G01** ✅ (Issue #142): coverage quality gate учитывает только hand-written production code, исключает build-generated и EF migration artifacts, показывает breakdown по production assemblies; публичный Bybit adapter усилен contract tests для mapping и provider boundary.
- **Tech-G02** ✅ (Issue #144): API имеет единый DB-backed runtime; обязательная persistence configuration приводит к startup failure при ошибке, PostgreSQL outage отражается через readiness, а `/alive` сохраняет liveness-семантику.
- **Tech-G03** ✅ (Issue #146): PostgreSQL integration tests сохраняют реальное Testcontainers coverage, но переносят обычную миграцию во fixture lifecycle, разделяют обычные сценарии на независимые группы A/B и держат migration-specific проверки на свежих per-scenario БД; по аудируемому benchmark median suite time снижен с 50.52s до 32.58s (35.5% improvement) без сокращения coverage.
- **Tech-G04** ✅ (Issue #148): `Authentication.IntegrationTests` используют один PostgreSQL Testcontainer с отдельными `TradeSystem` и `TradeSystemIdentity` databases; migrations, hosts, certificates и базовый Identity/OpenIddict seed выполняются на fixture lifecycle, а mutable state явно очищается между сценариями. Сохранены реальные OAuth/OIDC, JwtBearer, PostgreSQL и SignalR проверки. В сопоставимом Release/no-build benchmark с одной warm-up итерацией и пятью успешными измерениями все прогоны дали 32/32: before median — 266.81s (267.39 / 266.25 / 266.65 / 266.81 / 266.94), after median — 28.30s (28.17 / 28.29 / 28.30 / 28.43 / 28.52), improvement — 89.4%. Инициализация `AuthenticationIntegrationFixture` — 9.16s; самый медленный оставшийся сценарий `Updates_hub_closes_an_authenticated_websocket_when_the_token_expires` — 9.02s.
- **Tech-G05** ✅ (Issue #150): production EF Core read path списка позиций подтверждён opt-in PostgreSQL benchmark на `postgres:16-alpine` с deterministic seed из 250 000 positions, 8 users и 24 accounts. Финальный путь сохраняет single-query first page/explicit-account и использует bounded continuation: lookup owned accounts, один bounded query для одного account и bounded per-account fan-out для нескольких accounts с deterministic merge. Cursor predicate разделён на взаимоисключающие timestamp/UUID ranges, поэтому PostgreSQL использует seek conditions в deep continuation plans; Closed на 25/50/75/95% показал 90/92/90/92 removed rows. После исправления parser root `Plan` counters доступны: AFTER matrix зафиксировала `read=0` и фактические shared-hit counters для каждого query/depth. В AFTER-прогоне 3-account continuation выполнял 4 round trips и возвращал 153 bounded candidates; 12-account engineering probe — 13 round trips и 607 candidates. Mandatory first-page scenarios оставались representative (94–28 029 candidates), а `Rows Removed by Filter` агрегируется с учётом `Actual Loops`; total buffers не суммируются по дереву. Финальный набор indexes: `ix_positions_list_order`, `ix_positions_list_account_order`, partial `ix_positions_list_closed_order` по `(exchange_account_id, first_detected_at DESC, position_id DESC)` и SQL-managed `lower(instrument_id)` index. Benchmark не входит в обычный CI test loop и включается только через `ITS_RUN_POSITION_LIST_PERFORMANCE=1`.
- **Tech-G06** ✅ (Issue #152): нормализованы API composition root и concern-based host configuration без изменения runtime-поведения; authentication, realtime, error handling и serialization перенесены в focused registrations, `Authentication.TestSeeder` разделён на composition и one-shot operation с idempotency/password-mismatch smoke coverage. `Identity` и `Identity.Migrations` оставлены без искусственного structural refactor.
- **Tech-G07** ✅ (Issue #158): стабилизирован error contract `/api/v1`: generic framework exceptions больше не считаются validation failures и неожиданные ошибки сохраняют `500 internal_error` с diagnostics; явные validation failures остаются `400`; REST authentication/authorization возвращают `401 authentication_required` и `403 access_forbidden`; `position_not_evaluable` содержит явную машинную причину; OpenAPI и contract documentation синхронизированы.
- **Tech-G08** ✅ (Issue #162): нормализован agent-development context: root `AGENTS.md` стал repository control plane, Discovery/Delivery/PR Review разделены на project-owned skills, а Infrastructure и Identity получили локальные instructions. Project-owned и external skills явно разграничены; архитектурные invariants, Human Gates и source-of-truth hierarchy сохранены.
- **Tech-G09** ✅ (Issue #165): реализованы durable Approved Plan lifecycle, append-only Amendments, structural agent-assets validation и zero-permission PR workflow validation.
- **Tech-G10** ✅ (Issue #164): нормализованы границы ответственности API-контроллеров: response mapping и сложный query parsing вынесены в API-local components, v1 enum mapping сделан explicit, account-scoped portfolio endpoint отделён от lifecycle controller. HTTP, wire, OpenAPI и security contracts не изменены.
- **Tech-G11** ✅ (Issue #174 / PR #175): `SnapshotFreshness` переведён на стандартный Options pipeline с обязательным binding и `ValidateOnStart`, удалён скрытый fallback `SnapshotFreshnessOptions.Default`, добавлена строгая валидация обязательных секций, freshness thresholds и `StalenessProximityFactor`; host-level и focused regression tests закрепили fail-fast startup contract и существующее поведение operational runtime options без изменения публичных API-контрактов.
- **Tech-G12** ✅ (Issue #176 / PR #177): `Authentication:Audience` сделан обязательной runtime-конфигурацией без скрытого fallback; API и Identity получили согласованную fail-fast проверку PostgreSQL connection strings без startup connectivity gate; regression tests закрепили `CredentialProtection` и production Identity security invariants, а parser exceptions больше не переносят потенциально секретные значения в exception chain. OAuth/OIDC, readiness/liveness, public REST/realtime и business contracts не изменены.
- **Tech-G13** ✅ (Issue #178 / PR #179): унифицирован configuration contract служебных и design-time процессов: Identity migrations и обе EF Core design-time factory используют явный environment-only contract с fail-fast и secret-safe PostgreSQL validation без connectivity gate; `Authentication.TestSeeder` сохранён как one-shot процесс поверх стандартного `IConfiguration` без дублирования Identity persistence configuration; startup-only lifecycle закреплён тестами, `AGENTS.md` и README. Runtime API/Identity configuration, schema/migrations, OAuth/OIDC и публичные contracts не изменены.

## 4. Подтверждённое состояние проекта

### Уже реализовано

- ✅ Получение публичных рыночных данных Bybit.
- ✅ Расчёт EMA, RSI, ATR, SMA, упрощённого профиля объёма и классификации тренда.
- ✅ Анализ четырёх интервалов: 15 минут, 1 час, 4 часа и 1 день.
- ✅ Обработка стакана, потока сделок, ставки финансирования, открытого интереса и соотношения лонгов/шортов.
- ✅ Детерминированные `entryQuality`, `riskFlags`, рыночные теги, диагностика индикаторов и проверка свежести данных.
- ✅ Публичный `GET /api/market-analysis/{symbol}/llm-payload` со схемой `1.0`.
- ✅ Устаревший, но сохраняемый ради совместимости `POST /api/market-analysis/snapshot`.
- ✅ Изолированная OpenClaw-цепочка технического анализа и публикации публичного BTC-обзора в Telegram.
- ✅ Отдельный проект `Intelligence.TradeSystem.MarketIntelligence` с вычислениями и снимками рынка.
- ✅ Рыночный `MarketSnapshot` отделён от пользовательского `PortfolioSnapshot`.
- ✅ Публичный путь построения `llm-payload` не вызывает приватные методы Bybit.
- ✅ Добавлены интерфейсы возможностей биржи: `IMarketDataProvider`, `IDerivativesDataProvider`, `IPrivateAccountProvider`.
- ✅ Введены типизированные идентификаторы пользователя, биржевого аккаунта, позиции и инструмента.
- ✅ Реализованы `ExchangeAccount`, `Position` и устойчивая биржевая идентичность позиции с учётом `positionIdx`.
- ✅ Реализованы существенные изменения `New`, `Updated`, `Increased`, `Reduced`, `Closed`, `MarkedUnknown`, `MarkedStale` и `Recovered`, состояния отслеживания `Active`, `Unknown`, `Stale` и `Closed`, а также безопасная сверка снимков.
- ✅ Существенные изменения позиции фиксируются неизменяемыми записями `PositionChange`.
- ✅ Реализованы `PortfolioState`, агрегирование портфеля и базовая политика увеличения риска.
- ✅ Реализованы неизменяемый `PositionAssessment`, жизненный цикл `Recommendation` и раздельные словари `PositionAction`, `AddDecision`, `RiskIncreaseDecision` и `ReasonCode`.
- ✅ Реализованы единый воспроизводимый вход оценки позиции и `PositionAssessmentService`; направление позиции, market/portfolio context, fresh/partial/uncertain data и configuration identity учитываются явно.
- ✅ Реализована внешняя строгая JSON-конфигурация `PolicyDefinition` с canonical SHA-256 identity и валидацией.
- ✅ Реализована чистая детерминированная `RecommendationPolicy` со всеми семью `PositionAction`, независимым `AddDecision`, typed reasons, confidence/priority и консервативным maximum additional size.
- ✅ Реализованы typed invalidation/reevaluation conditions, `ValidUntil`, policy identity и persistence continuation metadata.
- ✅ Реализована `RecommendationStabilityPolicy`: semantic comparison, cooldown, hysteresis, pending confirmation и safety bypass.
- ✅ В PR #102 реализованы применение stability policy в `RecommendationService`, persisted baseline-bound pending state, PostgreSQL state repository, CAS/retry, user isolation и атомарная публикация/замена current recommendation.
- ✅ Safety guards запрещают повышение риска при stale, partial, uncertain и degraded данных независимо от внешней конфигурации.
- ✅ Сценарные тесты Stage E покрывают long/short, trend/flat, RSI, low volume/quality, liquidation, stop/breakeven и concentration в рамках текущей portfolio risk model.
- ✅ Добавлены архитектурные, доменные, прикладные, API-, модульные и интеграционные тесты.
- ✅ Базовая обвязка OpenTelemetry и проверки состояния сервиса присутствует в `ServiceDefaults`.
- ✅ Создан `Infrastructure` с EF Core `DbContext`, PostgreSQL provider, migrations, repository implementations и Testcontainers integration tests; Application repository ports подключены к сценариям подключения, синхронизации и recommendation workflow.
- ✅ Публичные и приватные возможности Bybit разделены; public client не использует пользовательские credentials, а private provider создаётся для конкретных credentials.
- ✅ Реализована основа OAuth/OIDC-аутентификации: отдельный Identity host, Identity/OpenIddict persistence, Authorization Code + PKCE (S256), signed non-encrypted JWT, discovery/JWKS и JwtBearer resource server.
- ✅ Реализована изоляция C-06: user-delegated principal явно маркируется, `sub` преобразуется в Domain `UserId`, user-owned repository operations требуют явный scope, а cross-user reads/writes проверены на PostgreSQL и через реальный Bearer E2E.
- ✅ PostgreSQL schema и migrations реализованы; постоянное хранение доменного состояния доступно через Application repository ports.
- ✅ Реализовано безопасное хранение API credentials Bybit в authenticated encrypted form; user-scoped store поддерживает CAS rotate/revoke и master-key reprotection, без secrets в БД, логах и ответах.
- ✅ Реализованы подключение Bybit-аккаунта только для чтения, ручная и фоновая синхронизация баланса, открытых позиций и `PortfolioState`.
- ✅ F-02 первоначально опубликовал lifecycle `/api/v1/exchange-accounts`; после G-02 канонические management-операции list/connect/reconnect/rename/verify/credential rotation/disconnect находятся под `/api/v1/me/exchange-accounts`, а account-scoped sync и portfolio сохраняются под `/api/v1/exchange-accounts/{id}`; pre-v1 routes удалены.
- ✅ F-03 публикует `/api/v1/positions` с SQL-side cursor pagination, фильтрами `exchangeAccountId`/`trackingState`/`symbol`/`side`, стабильным порядком и opaque versioned cursor.
- ✅ F-03 публикует `/api/v1/positions/{id}` как user-scoped current-state карточку без `PositionChanges`, timeline, evaluation и market context, а `/api/v1/exchange-accounts/{id}/portfolio` — account-scoped summary без встроенного списка позиций.
- ✅ F-04 публикует user-scoped `/api/v1/positions/{id}/market` и `/api/v1/positions/{id}/candles`, получая market identity из позиции и не смешивая пользовательское состояние с public market-analysis API.
- ✅ F-05 публикует user-scoped GET/POST evaluation с согласованными assessment + nullable current recommendation, temporal/input identity и сохранением safety semantics stale/partial/uncertain данных.
- ✅ F-06 публикует user-scoped timeline позиции с persisted position changes, assessments/evaluations и recommendations, cursor pagination и repeatable type filter.
- ✅ F-07 публикует user-scoped SignalR boundary `/hubs/v1/updates` с invalidation-only событиями `exchangeAccount.updated`, `portfolio.updated`, `position.updated` и `evaluation.updated`; native/token clients используют Bearer, browser integration остаётся за BFF этапа G, а актуальное состояние после события или reconnect восстанавливается через REST.
- ✅ G-02 даёт Web-управление read-only подключениями Bybit через React и явные BFF endpoints `/bff/me/exchange-accounts/**`: список, включая отключённые подключения, добавление, переименование, проверку, замену ключей, отключение и восстановление. Management API перенесён на `/api/v1/me/exchange-accounts`, подключение получило обязательное пользовательское название; sync и portfolio остаются account-scoped под `/api/v1/exchange-accounts/{id}`.
- ✅ G-03 даёт Web-обзор выбранного подключения через явные BFF endpoints portfolio, manual sync и positions: account-level капитал и нереализованный PnL в USD, количество текущих позиций, экспозицию, сгруппированную по активу расчёта без суммирования разных активов, свежесть/полноту данных и списки текущих и закрытых позиций с фильтрами и cursor pagination. Позиция хранит exchange-neutral `SettlementAsset`, а стоимость и PnL позиции выражены в этом активе. Risk classification, evaluation и recommendation в обзор не входят.
- ✅ G-04 даёт Web-страницу позиции `/app/positions/{id}` через явные BFF endpoints позиции, market context, свечей и evaluation: параметры позиции в её активе расчёта, свечной график `15m/1h/4h/1d` с уровнями позиции и ближайшими support/resistance, рыночный контекст, последнюю оценку с качеством данных и причинами, рекомендацию с условиями пересмотра и ручную переоценку по явной команде пользователя (CSRF, без sync и автоматических повторов). UI отличает истёкшую оценку и более свежий market context от снимка, использованного в оценке; отсутствие рекомендации не подменяется действием «Удерживать».
- ✅ G-05 даёт на странице позиции историю её событий через явный BFF endpoint timeline (allowlist `pageSize`, `type`, `cursor`): изменения позиции, оценки и рекомендации в порядке API с раскрываемыми подробностями, фильтром типов, продолжением по cursor и ручным обновлением. История загружается только при раскрытии блока, без polling, sync и повторной оценки; изменение позиции показывается как наблюдённое изменение состояния, а не как ордер или исполнение.
- ✅ G-06 / PR-4 подключил серверное автоматическое приватное realtime-наблюдение поддерживаемых read-only аккаунтов Bybit: обнаружение аккаунтов, управляемые долгоживущие providers, начальную и восстановительную REST-сверку, generation fencing при смене credentials, heartbeat, восстановление и ограниченную остановку; полнота полного G-06 этим не подтверждается.
- ✅ G-06 / PR-5 добавил общую публичную подписку Bybit Linear ticker для инструментов поддерживаемых незакрытых позиций, монотонное сохранение последней подтверждённой mark price в PostgreSQL без записи каждого тика, read-time freshness с порогом 5 секунд и независимую `indicativePositionValue = size × markPrice` для подтверждённых USDT/USDC Linear-позиций. Детерминированный расчёт размещён в `MarketIntelligence`. Закреплены защищённая деградация при неподтверждённом закрытии и неопределённом failed-start, блокировка потенциально дублирующих подписок, generation fencing и регрессионные Exchange/PostgreSQL-тесты. PR-6 / [PR #221](https://github.com/vbondarev/intelligence.trade.system/pull/221) публикует аддитивные REST v1-поля `realtimeObservation`, `factualFreshness`, `valuationFreshness` и `marketValuation`; независимые категории свежести и ранее согласованная семантика `isFresh` сохранены.
- ✅ G-06 / PR-6 в целевом состоянии после успешного слияния PR #221 предоставляет user-scoped состояние приватного realtime-наблюдения, фактическую и агрегированную рыночную свежесть портфеля, позиционную read-time `marketValuation`, телеметрию transport, apply, drop, reconciliation, recovery и latency, synthetic REST-visible pipeline, воспроизводимую проверку AC-13, эксплуатационный runbook и контрактные тесты. Реальный p95 ≤ 5 секунд не подтверждён; AC-12 остаётся `DEFERRED / NOT_VERIFIED` → Issue #222.
- ✅ G-07 / Issue #223 / [PR #224](https://github.com/vbondarev/intelligence.trade.system/pull/224) — реализация завершена и вошла в `develop`: браузер подключается к SignalR через same-origin BFF без выдачи OAuth tokens JavaScript; BFF проверяет сессию, Origin и пользовательскую идентичность, передаёт четыре события SignalR v1 и отзывает соединения при завершении сессии. React перечитывает применимые REST-ресурсы после инвалидаций и `bff.realtime.ready`, восстанавливает состояние после разрыва, защищает фильтры, cursor и асинхронные ответы. Сквозной тест подтверждает путь через PostgreSQL, outbox, SignalR, BFF и Web без F5, ручной синхронизации и скрытой оценки позиции.
- ✅ H-01–H-03 обеспечивают плановую и досрочную переоценку активных позиций и сохраняют сравнение двух последовательных успешных оценок.
- ✅ H-04 в целевом состоянии после успешного слияния [PR #339](https://github.com/vbondarev/intelligence.trade.system/pull/339) сохраняет и публикует события сопровождения по результату успешной оценки. API включает их в историю при явном `type=monitoring`, Web показывает их в истории по умолчанию и восстанавливает через REST после разрыва.
- ✅ Legacy public market-analysis compatibility boundary сохранён: `OpenPositionSnapshot` и `PortfolioSnapshot` остаются wire types, `POST /api/market-analysis/snapshot` возвращает `PortfolioSnapshot.Unavailable`, а пользовательский portfolio source of truth — `Position` / `PortfolioState` / `/api/v1/*`. `PortfolioSnapshotAssembler` удалён по Approved Plan Amendment Issue #189, поэтому settlement-aware position values не проецируются в USD-labelled legacy поля без currency conversion.
- ✅ `ExchangeAccount` хранит обязательную provider-side identity (для Bybit — `userID`); CAS/persistence запрещают её перепривязку к существующему `ExchangeAccountId`, а credentials другого account/subaccount отклоняются как controlled conflict.
- ✅ Синхронизация защищена независимыми watermark для баланса и позиций, CAS/retry на persistence boundary и идемпотентной обработкой повторных и устаревших наблюдений без повторного provider IO.
- ✅ Реализован PostgreSQL transactional outbox для versioned application events и SignalR invalidation: at-least-once dispatcher, idempotency consumers по EventId и causal ordering по PositionId + PositionChangeSequence; dispatcher включён по умолчанию после регистрации handlers для всех persisted event types.
- ✅ Реализован общий process-local кэш публичного `MarketSnapshot` с коротким TTL и per-key single-flight; ключ содержит только `ExchangeId`, нормализованный `Symbol` и `MarketCategory`, без пользовательских и приватных измерений.
- ✅ В PR #105 устранена частично сконфигурированная DI-модель `RecommendationService`, зафиксирован SDK и усилен CI quality gate перед этапом F.

### Частично реализовано

- 🟡 G-08 / [Issue #225](https://github.com/vbondarev/intelligence.trade.system/issues/225) / [PR #227](https://github.com/vbondarev/intelligence.trade.system/pull/227) — адаптивная оболочка, улучшения клавиатурной и семантической доступности, таблица свечей и ценовых уровней, предупреждение и продление сессии, обновлённый вход Identity и пауза автообновления с сохранением REST recovery. В целевом состоянии [PR #232](https://github.com/vbondarev/intelligence.trade.system/pull/232) завершено исправление фокуса при клавиатурной пагинации истории. Приёмка остаётся открытой.
- 🟡 G-09 — базовая дизайн-система и единая обработка ошибок реализованы ([PR #229](https://github.com/vbondarev/intelligence.trade.system/pull/229)). Issue [#228](https://github.com/vbondarev/intelligence.trade.system/issues/228) закрыта. Остаток AC‑07 отслеживается в [#230](https://github.com/vbondarev/intelligence.trade.system/issues/230). Приёмка G‑09 остаётся открытой.

### Есть только как заготовка

- 🟡 Наблюдаемость охватывает синхронизацию и фоновые переоценки H-05. В диагностике переоценки видны задержка, длительность и исход. H-06 добавляет обнаружение сбоев outbox и адресное восстановление. Пользовательские уведомления относятся к этапу I, маршрутизация эксплуатационных алертов — к L-07.

### Пока отсутствует

- ⬜ AC-12 — эксплуатационное подтверждение Bybit `creationTime` → REST-visible p95 ≤ 5 секунд: `DEFERRED / NOT_VERIFIED`, [Issue #222](https://github.com/vbondarev/intelligence.trade.system/issues/222).
- ⬜ Уведомления о риске конкретной позиции.
- ⬜ Расширенная portfolio analytics и correlation model; это развитие перенесено в этап M и не является критерием завершения Stage E.

## 5. Дорожная карта

### Этап A. Завершить архитектурный фундамент

Статус этапа: ✅ Завершён.

Цель: довести начатое в PR #28 разделение до устойчивой целевой границы, не меняя поведение рыночного анализа.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| A-01 | Зафиксировать контракты `llm-payload` 1.0 и legacy snapshot | ✅ | Контрактные API-тесты проходят |
| A-02 | Выделить `MarketIntelligence` и перенести вычислительную логику | ✅ | Модуль не зависит от API, Bybit.Net и инфраструктуры |
| A-03 | Отделить публичный `MarketSnapshot` от портфеля | ✅ | Публичный путь не вызывает `IPrivateAccountProvider` |
| A-04 | Ввести нейтральные интерфейсы возможностей биржи | ✅ | Прикладной слой зависит от интерфейсов, а не от Bybit.Net |
| A-05 | Разделить адаптер Bybit на Public, Private, Mapping и ClientFactory | ✅ | Публичный клиент не содержит пользовательских ключей; приватный создаётся для конкретного аккаунта перед реализацией синхронизации |
| A-06 | Перенести интерфейсы из общего `Abstractions` в прикладные функциональные области | ✅ | Прикладные порты находятся рядом со своими сценариями |
| A-07 | Удалить временный `IBybitProvider` после перевода потребителей | ✅ | В solution нет зависимостей от интерфейса совместимости |
| A-08 | Актуализировать README под новое видение продукта | ✅ | README различает текущие возможности и целевой продукт |

Архитектурный фундамент завершён в PR #28 и #34. Этапы B–F и технические задачи Tech-G01 — Tech-G13 завершены. G-01 завершён в PR #181, G-02 — по Issue #184, G-03 — по Issue #189, G-04 — по Issue #193, G-05 — по Issue #198; G-06 завершён после слияния PR #221; G-07 завершён после слияния PR #224.

### Этап B. Создать бизнес-домен сопровождения позиций

Статус этапа: ✅ Завершён.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| B-01 | Ввести типизированные идентификаторы пользователя, аккаунта, позиции и инструмента | ✅ | Идентификаторы нельзя случайно смешать между сущностями |
| B-02 | Создать `ExchangeAccount` (рабочее название в старом плане — `TradingAccount`) | ✅ | Есть системный ID, биржа, статус подключения, возможности, время синхронизации и последняя ошибка; секреты не входят в доменную сущность |
| B-03 | Создать `Position` и устойчивую идентичность позиции | ✅ | Учтены аккаунт, символ, сторона и Bybit `positionIdx`; хранятся первое обнаружение и последнее обновление |
| B-04 | Реализовать переходы позиции | ✅ | Проверены события New, Updated, Increased, Reduced, Closed, MarkedUnknown, MarkedStale и Recovered, а также состояния Active, Unknown, Stale и Closed |
| B-05 | Создать историю существенных изменений позиции | ✅ | Хранятся размер, средняя цена, mark price, PnL, ликвидация, причина и время изменения |
| B-06 | Создать `PortfolioState` и базовую политику риска | ✅ | Считаются экспозиция, концентрация, PnL, используемый и свободный капитал, свежесть |
| B-07 | Создать неизменяемый `PositionAssessment` | ✅ | Хранятся входные версии, причины, версия правил и срок действия |
| B-08 | Создать жизненный цикл `Recommendation` | ✅ | Поддержаны Active, Acknowledged, Dismissed, Superseded и Expired |
| B-09 | Зафиксировать действия, решение по увеличению позиции и коды причин | ✅ | Действие по позиции отделено от разрешения или запрета увеличения риска |

Результат этапа: в PR #38, #40, #42, #44 и #46 создан и покрыт тестами чистый домен без EF Core, ASP.NET Core, Bybit.Net и LLM SDK.

### Этап C. Добавить хранение, безопасность и пользователей

Статус этапа: ✅ Завершён.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| C-01 | Создать проект `Infrastructure` | ✅ | Зависимости соответствуют архитектурным правилам |
| C-02 | Подключить PostgreSQL и миграции | ✅ | Чистая PostgreSQL база разворачивается первой содержательной migration; design-time factory поддерживает list/update |
| C-03 | Сохранять аккаунты, позиции, версии, портфели, оценки и рекомендации | ✅ | Состояние и история восстанавливаются после перезапуска через Application repository ports |
| C-04 | Добавить оптимистическую конкурентность | ✅ | Compare-and-swap через версии для ExchangeAccount/Position/Recommendation, без retry на обычном repository save; покрыто PostgreSQL-тестами |
| C-05 | Принять ADR по универсальной стратегии аутентификации | ✅ | Принят client-agnostic contract: OAuth 2.0/OpenID Connect, Bearer access tokens и signed JWT для защищённого API; browser cookie допускается только на BFF boundary |
| C-05A | Реализовать основу OAuth/OIDC-аутентификации универсального API | ✅ | Реализованы explicit migration lifecycle, отдельные Identity/OpenIddict persistence и deployable host, Authorization Code + PKCE (S256), signed short-lived non-encrypted JWT, public issuer/internal backchannel для discovery/JWKS, discovery scopes, lockout, overlapping signing keys, JwtBearer validation, Compose-level protected Bearer smoke и PostgreSQL integration tests; stable user-delegated `sub` → Domain `UserId`, public endpoints anonymous. См. ADR-0003 |
| C-06 | Реализовать разграничение данных по `UserId` | ✅ | User-delegated `sub` сопоставляется с Domain `UserId`; user-owned операции изолированы по владельцу и подтверждены PostgreSQL и Bearer E2E-тестами |
| C-07 | Реализовать шифрование, отзыв и ротацию ключей Bybit | ✅ | Ключи не хранятся открыто и не попадают в ответы и логи; user-scoped store поддерживает CAS rotate/revoke и master-key reprotection |
| C-08 | Добавить интеграционные тесты с PostgreSQL | ✅ | Проверены migrations, relational constraints, persistence round-trip, concurrency, user isolation, OAuth/OIDC и credential security на реальном PostgreSQL через Testcontainers |

### Этап D. Подключить аккаунт Bybit только для чтения и синхронизацию

Статус этапа: ✅ Завершён.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| D-01 | Подключить, проверить и отключить аккаунт | ✅ | При подключении подтверждаются права только на чтение |
| D-02 | Синхронизировать баланс и открытые позиции | ✅ | Баланс, открытые позиции и PortfolioState синхронизируются и сохраняются |
| D-03 | Реализовать согласование состояния с биржей | ✅ | Partial/Failed observations не закрывают позиции; неподтверждённые данные переходят в Unknown/Stale; последний известный balance сохраняется; успешное наблюдение восстанавливает Connected/Active state |
| D-04 | Обеспечить идемпотентность и защиту от ответов не по порядку | ✅ | Повторный запуск не создаёт дубликаты и не откатывает новую версию |
| D-05 | Добавить фоновую синхронизацию активных аккаунтов | ✅ | Известны задержка задания и время последней успешной синхронизации |
| D-06 | Публиковать события открытия, изменения, закрытия и ошибки синхронизации | ✅ | Последующие подсистемы получают устойчивые прикладные события |
| D-07 | Добавить общий кэш публичного рыночного снимка | ✅ | Один process-local снимок используется несколькими пользователями без смешивания приватных данных; cache key содержит только ExchangeId, Symbol и MarketCategory, а single-flight устраняет дублирующие сборки |

Результат этапа: пользователь подключает Bybit с правами только на чтение; состояние баланса и позиций сохраняется, восстанавливается после перезапуска и монотонно сходится при ручных, фоновых и конкурентных sync. Публичный `MarketSnapshot` кэшируется в процессе с коротким TTL и single-flight, без пользовательских или приватных измерений.

### Этап E. Реализовать детерминированное сопровождение позиции

Статус этапа: ✅ Завершён.

Граница этапа: этап E завершается на детерминированной оценке позиции, формировании рекомендации, её стабилизации и application/persistence workflow публикации. Пользовательский REST/SignalR-доступ к этим возможностям относится к этапу F, а непрерывный автоматический запуск и повторная оценка активных позиций — к этапу H.

Рекомендация состоит из двух независимых решений:

1. `RecommendedAction` — что делать с уже открытой позицией: `Hold`, `Watch`, `ProtectProfit`, `Reduce`, `Close`, `MoveStop` или `TakePartialProfit`.
2. `AddDecision` — допустимо ли увеличивать риск: `NotEvaluated`, `DoNotAdd` или `AddAllowed`.

Такое разделение не допускает двусмысленности вроде «удерживать позицию» и одновременно неявно разрешать её усреднение. `AddAllowed` проходит отдельные hard guards портфельного риска, расстояния до ликвидации, слома исходного сценария и ограничивается рассчитанным maximum additional size.

Политика рекомендаций отделена от вычисления оценки позиции. Внешняя конфигурация хранит пороги, лимиты, коэффициенты и временные параметры в строгом JSON и загружается в типизированный `PolicyDefinition` с обязательной валидацией. Критические safety-инварианты, включая запрет повышения риска при stale/partial/uncertain данных, остаются в C# и не могут быть отключены внешней конфигурацией. Каждая использованная политика имеет стабильную version/hash identity, поэтому рекомендация воспроизводима по тем же входным данным. Полноценный собственный DSL не является обязательным результатом первого MVP.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| E-01 | Собрать единый вход оценки: позиция, рынок, портфель, политика риска, свежесть и идентичность конфигурации политики | ✅ | Входные данные версионируются и воспроизводимы; зафиксированы версия и hash применяемого `PolicyDefinition` |
| E-02 | Реализовать `PositionAssessmentService` | ✅ | Для одной позиции создаётся объяснимая неизменяемая оценка |
| E-03 | Оценивать тренд, моментум, уровни, PnL, волатильность, стоп, безубыток и ликвидацию | ✅ | Все вычисленные признаки имеют коды причин и тесты; направление позиции учитывается при интерпретации рынка |
| E-04 | Реализовать версионируемую `RecommendationPolicy` с внешним `PolicyDefinition` | ✅ | Параметры политики загружаются из строгой JSON-конфигурации; identity вычисляется как canonical SHA-256; одинаковый assessment, policy и `asOf` дают одинаковый результат |
| E-05 | Добавить `RecommendedAction` | ✅ | Поддержаны Hold, Watch, ProtectProfit, Reduce, Close, MoveStop и TakePartialProfit; каждое действие имеет typed reasons, confidence, priority и ограниченный assessment validity срок |
| E-06 | Добавить `AddDecision` | ✅ | `DoNotAdd` объясняет запрет; `AddAllowed` проходит hard guards, фиксирует conditions и рассчитывает консервативный maximum additional position value/quantity |
| E-07 | Добавить условия отмены и следующей проверки | ✅ | PR #98: рекомендация содержит typed invalidation/reevaluation conditions, valid-until, policy identity и PostgreSQL continuation metadata |
| E-08 | Защититься от дребезга рекомендаций | ✅ | E-08.1 PR #100: чистая доменная anti-chatter/stability policy; E-08.2 PR #102: application orchestration, PostgreSQL pending state, CAS/retry, user isolation и атомарная публикация/замена recommendation |
| E-09 | Запретить повышение риска при устаревших, неполных или неопределённых данных | ✅ | Hard guard выполняется до configurable rules: legacy/degraded data всегда дают Watch + DoNotAdd; внешняя policy не может его отключить |
| E-10 | Добавить сценарные тесты long/short и пограничных рисков | ✅ | Покрыты trend, flat, RSI, low volume/quality, liquidation, stop/breakeven, concentration и long/short в рамках текущей portfolio risk model; correlation model перенесена в этап M как расширение portfolio analytics |

Результат этапа: система детерминированно оценивает позицию и формирует устойчивую рекомендацию без зависимости от ИИ и без исполнения сделок; одинаковые входные данные и зафиксированная версия внешней политики воспроизводят одно и то же решение, а критические ограничения безопасности остаются частью кода. Persisted anti-chatter state предотвращает ненужную смену рекомендаций, а publication/replacement current recommendation выполняются атомарно и user-scoped.

### Этап F. Создать пользовательский API и обновления в реальном времени

Статус этапа: ✅ Завершён.

Цель: опубликовать уже реализованные возможности backend через стабильный client-agnostic API, ориентированный на реальные пользовательские сценарии, а не на прямое отображение внутренних доменных агрегатов.

Граница этапа:

- F не реализует React/BFF — это этап G;
- F не запускает непрерывную переоценку позиций — это этап H;
- F не вводит Telegram UX для acknowledge/dismiss — это этап I;
- F не создаёт cross-account portfolio analytics — это последующее расширение этапа M;
- публичный market-analysis API сохраняется независимо и не становится контрактом React-клиента; `POST /api/market-analysis/snapshot` остаётся legacy endpoint;
- lifecycle read-only биржевых аккаунтов опубликован в F-02; в G-02 management routes по pre-release policy v1 перенесены на `/api/v1/me/exchange-accounts` без compatibility alias, а account-scoped sync и portfolio остались под `/api/v1/exchange-accounts/{id}`; временный pre-v1 `api/exchange-accounts` удалён в F-02;
- F реализует SignalR boundary самого resource server, но browser transport остаётся частью BFF-интеграции этапа G: access token не передаётся в browser JavaScript.

Минимальный API:

```text
# Биржевые аккаунты
POST   /api/v1/me/exchange-accounts
GET    /api/v1/me/exchange-accounts
PATCH  /api/v1/me/exchange-accounts/{id}
POST   /api/v1/me/exchange-accounts/{id}/verify
PUT    /api/v1/me/exchange-accounts/{id}/credentials
DELETE /api/v1/me/exchange-accounts/{id}
POST   /api/v1/exchange-accounts/{id}/sync
GET    /api/v1/exchange-accounts/{id}/portfolio

# Позиции
GET    /api/v1/positions
GET    /api/v1/positions/{id}
GET    /api/v1/positions/{id}/market
GET    /api/v1/positions/{id}/candles
GET    /api/v1/positions/{id}/evaluation
POST   /api/v1/positions/{id}/evaluation
GET    /api/v1/positions/{id}/timeline

# Поддерживающий endpoint аутентифицированного пользователя — уже существует
GET    /api/v1/auth/me

# Realtime resource-server boundary
/hubs/v1/updates
```

Семантика ключевых ресурсов:

1. `exchange-accounts/{id}/sync` синхронизирует приватное состояние биржевого аккаунта: баланс, позиции и account-scoped `PortfolioState`. Он не запускает скрытую переоценку всех позиций.
2. `positions/{id}/evaluation` объединяет текущий `PositionAssessment` и связанную текущую `Recommendation` в один согласованный пользовательский read model. `POST` явно запускает переоценку позиции, но не подменяет stale/partial private state автоматическим account sync. Read model обязан явно показывать временную и версионную идентичность расчёта: как минимум `evaluatedAt`, `validUntil`, версии/идентичность входной позиции, portfolio state и market snapshot либо эквивалентные стабильные поля, позволяющие отличить старый evaluation от свежего `/market`. `recommendation` допускается `null`, если для assessment нет текущей опубликованной recommendation.
3. `exchange-accounts/{id}/portfolio` отражает текущий `PortfolioState` одного биржевого аккаунта. Отдельный `/portfolio/risk` не нужен: портфельные метрики входят в portfolio response, а решение о допустимости увеличения риска конкретной позиции входит в evaluation.
4. `GET /api/v1/positions` является user-scoped постраничным списком. Для первого MVP контракт должен поддерживать как минимум фильтры `exchangeAccountId`, `trackingState`, `symbol` и `side`. По умолчанию выдаются актуальные позиции, требующие сопровождения (`Active`, `Unknown`, `Stale`); закрытые позиции не смешиваются с основным рабочим списком и доступны только при явном фильтре/историческом сценарии.
5. `positions/{id}/market` возвращает актуальный пользовательский market context для карточки позиции; `positions/{id}/candles` возвращает свечи для графика. React не должен использовать public market-analysis API как основной UI contract.
6. Базовый контракт `positions/{id}/timeline` на этапах F–G объединяет доступную пользовательскую историю существенных изменений позиции, assessments/evaluations и recommendations и поддерживает cursor pagination и фильтры. H-04 аддитивно расширяет timeline событиями сопровождения с явным включением через `type=monitoring`.
7. `PUT /exchange-accounts/{id}/credentials` проверяет новую read-only пару credentials и ротирует её только для того же provider-side аккаунта: стабильные `ExchangeAccountId` и provider identity не меняются; credentials другого account/subaccount отклоняются без mutation persisted credentials/account state.
8. SignalR отправляет только user-scoped сообщения об изменении/инвалидации состояния (`exchangeAccount.updated`, `portfolio.updated`, `position.updated`, `evaluation.updated` или эквивалентные версионированные контракты). Полное актуальное состояние клиент получает через REST. Native/token clients подключаются к hub с Bearer access token; browser использует browser-specific BFF integration, определяемую в G-01/G-07, и не получает access token в JavaScript.
9. Публичные операции `acknowledge` и `dismiss` не входят в F до определения их пользовательской семантики. В частности, `dismiss` нельзя публиковать как API-команду до решения, должно ли отклонение скрывать рекомендацию, приостанавливать её или действовать до существенного изменения состояния.
10. OpenAPI и контрактные тесты сопровождают API инкрементально: каждый PR F-02 — F-07, который добавляет или меняет публичный v1/realtime contract, обязан обновить соответствующие OpenAPI/API tests. SignalR wire contract проверяется отдельно от OpenAPI: имена client-facing событий и сериализованные payload schemas должны быть зафиксированы serialization/approval tests. F-08 является финальной фиксацией полноты, стабильности и пригодности контракта для последующей генерации React client/types, а не первым моментом документирования API.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| F-01 | Зафиксировать структуру `/api/v1`, миграцию pre-v1 routes и стабильные пользовательские контракты | ✅ | Зафиксированы v1 DTO/read models, JSON/ProblemDetails/cursor conventions, route-scoped serialization и OpenAPI enum contract; pre-v1 `api/exchange-accounts` временно сохранён без v1 alias; public market-analysis boundary не изменена; решения покрыты API/HTTP contract tests |
| F-02 | Реализовать API жизненного цикла биржевого аккаунта | ✅ | Пользователь может получить список подключений, подключить read-only аккаунт с обязательной provider identity, повторно проверить credentials/permissions, безопасно ротировать credentials только в пределах того же provider-side аккаунта без смены `ExchangeAccountId`/identity, запустить sync и отключить аккаунт; OpenAPI/API tests обновлены вместе с контрактом |
| F-03 | Реализовать read API позиций и account-scoped портфеля | ✅ | Доступны постраничный список с фильтрами `exchangeAccountId`/`trackingState`/`symbol`/`side`, карточка позиции и `PortfolioState` конкретного exchange account; по умолчанию закрытые позиции не смешиваются с активным рабочим списком; cross-user доступ скрыт; общий cross-account `/portfolio` не имитируется без соответствующей доменной модели; OpenAPI/API tests обновлены |
| F-04 | Реализовать position-scoped market context и свечи | ✅ | Страница позиции получает рыночные показатели и candle series через `/api/v1`, не завися от public market-analysis API; backend определяет exchange/symbol/category из user-scoped позиции; OpenAPI/API tests обновлены |
| F-05 | Реализовать единый evaluation workflow и read model | ✅ | `GET evaluation` возвращает согласованные assessment + nullable current recommendation и явные `evaluatedAt`/`validUntil`/input version-or-identity metadata; `POST evaluation` запускает расчёт без неявного private sync и сохраняет safety semantics stale/partial/uncertain данных; OpenAPI/API tests обновлены |
| F-06 | Реализовать timeline позиции, cursor pagination и фильтры | ✅ | История позиции, assessments/evaluations и recommendation changes доступны единым пользовательским timeline без загрузки всей истории. OpenAPI/API tests обновлены. События сопровождения относятся к H-04 |
| F-07 | Реализовать SignalR и user-scoped группы/события инвалидации | ✅ | Пользователь не может подписаться на данные другого пользователя; native/token clients используют Bearer; browser token не раскрывается JavaScript и будущая browser-интеграция оставлена за BFF в G; после события или reconnect клиент может восстановить актуальное состояние через REST; имена client-facing событий и сериализованные payload contracts покрыты serialization/approval tests, а несовместимое изменение wire contract требует новой версии |
| F-08 | Финализировать OpenAPI и контрактные проверки пользовательского API | ✅ | OpenAPI полностью описывает auth, ProblemDetails, pagination, filters, enums и v1 endpoints; проверена согласованность REST и realtime контрактов F-02 — F-07 и пригодность для последующей генерации типов/клиента React |

Результат этапа: backend предоставляет стабильный пользовательский API для управления read-only биржевыми подключениями, чтения позиции и account-scoped портфеля, получения рынка/свечей, явного evaluation и timeline; SignalR безопасно сообщает об изменениях, а REST остаётся источником актуального состояния. Контракты сопровождаются OpenAPI/tests по мере появления, а browser authentication boundary не нарушает BFF-модель.

### Этап G. Создать основной Web-клиент и realtime-контур

Статус этапа: 🚧 В работе. G-01–G-07 завершены. G-08 выполнен частично. Реализация G-09 выполнена. Приёмка G-08 и G-09 остаётся открытой. Условия релиза сохраняются.

Цель: завершить основной пользовательский Web-сценарий первого MVP — не только React-интерфейс и browser realtime transport, но и полный путь от изменения фактического состояния биржи до автоматического обновления открытого Web:

```text
Bybit → Backend → persisted state / application events → SignalR → BFF → React
```

Stage G поэтому является cross-stack этапом и включает backend/exchange realtime-ingress фактического состояния. Это расширение сделано ради законченного end-to-end Web-сценария и не переносит в G интеллектуальное сопровождение: автоматическая повторная оценка, сравнение, определение существенности и monitoring events остаются этапом H. Архитектурные границы зафиксированы в [ADR-0006](docs/adr/0006-bybit-realtime-observation-and-reconciliation.md).

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| G-01 | Создать каркас адаптивного приложения, BFF и вход пользователя | ✅ | Работают React shell, BFF/session integration с `Intelligence.TradeSystem.Identity`, OAuth/OIDC login flow, CSRF protection для cookie-based BFF session, защищённые маршруты и восстановление browser session; access token не попадает в browser JavaScript. Вместе с фактически принятой архитектурой React/BFF создаются или синхронизируются локальные frontend agent instructions, фиксирующие только долговечные принятые решения и не вводящие несогласованные технологии или architecture patterns |
| G-02 | Реализовать управление подключением Bybit только для чтения | ✅ | Пользователь видит активные и `Disabled` подключения, задаёт и меняет `DisplayName`, добавляет и проверяет read-only Bybit account, безопасно заменяет credentials, отключает и восстанавливает подключение; Web работает через explicit BFF `/bff/me/exchange-accounts/**`, а canonical management API — `/api/v1/me/exchange-accounts/**` |
| G-03 | Реализовать сводку account-scoped портфеля и список позиций | ✅ | Для выбранного подключения видны фактические account-level капитал и PnL, количество текущих позиций, экспозиция по активу расчёта без суммирования разных активов, свежесть, полнота и состояние синхронизации; доступна ручная синхронизация; стоимость и PnL позиции показываются в её активе расчёта; список использует фильтры v1 API и не смешивает закрытую историю с текущими позициями по умолчанию. Risk classification позиций относится к последующим этапам |
| G-04 | Реализовать страницу позиции | ✅ | Видны параметры сделки, график, market context, ключевые уровни, evaluation, рекомендация, причины, временная валидность и условия пересмотра; UI способен отличить свежий market context от более старого evaluation |
| G-05 | Реализовать timeline позиции | ✅ | Видны увеличение, уменьшение и закрытие позиции, исторические оценки и каждая сохранённая рекомендация через единый постраничный timeline без предположения об изменении рекомендуемого действия. События сопровождения относятся к H-04 |
| G-06 | Реализовать realtime-наблюдение фактического состояния Bybit и reconciliation | ✅ | Backend автоматически и с минимальной разумной задержкой получает фактические изменения активных read-only аккаунтов и их позиций, используя realtime-возможности биржи; актуальность live market-derived valuation обеспечивается отдельно от приватного наблюдения, без предположения, что любое изменение PnL инициирует private account event; полная REST-синхронизация сохраняется для начального состояния, восстановления после разрыва наблюдения, контрольной сверки и ручного recovery; duplicate, delayed и out-of-order observations не нарушают monotonicity/idempotency invariants этапа D; потеря актуальности наблюдения представляется явным degraded/stale состоянием; принятые изменения проходят через существующий state/application event/outbox pipeline; фактическое обновление не запускает скрытую повторную evaluation |
| G-07 | Подключить SignalR с восстановлением через REST через BFF-compatible browser integration | ✅ Завершено | Browser подключается к realtime без выдачи access token в JavaScript; realtime-события инвалидируют соответствующее клиентское состояние; после разрыва соединения клиент перечитывает актуальные REST resources; подтверждён полный поток «persisted backend change → SignalR invalidation → browser REST recovery → обновление Web без F5 и ручной синхронизации» |
| G-08 | Добавить адаптивность и базовую доступность | 🟡 Частично | Основные сценарии работают на телефоне и компьютере |
| G-09 | Зафиксировать базовую дизайн-систему и обработку ошибок | 🟡 Частично | React использует уже стабилизированный backend error contract: validation/auth/not-found/conflict/unavailable/internal, а также loading/stale/risk состояния отображаются единообразно по machine-readable semantics без разбора человекочитаемого `detail` |

**Лимит JSON-тела запросов BFF, follow-up к G-02 — ✅ Завершено.** В целевом состоянии после слияния [PR #234](https://github.com/vbondarev/intelligence.trade.system/pull/234) [Issue #186](https://github.com/vbondarev/intelligence.trade.system/issues/186) выполнена. Для добавления или восстановления подключения, переименования и замены ключей BFF принимает JSON-тело до 8 192 байт включительно. При превышении, в том числе без `Content-Length`, BFF возвращает пустой `413` с `Cache-Control: no-store` до вызова business API. Подробности зафиксированы в [Web BFF contract](docs/web-bff-contract.md).

**Отложенная загрузка страницы позиции, follow-up к G-04 — ✅ Завершено.** [Issue #197](https://github.com/vbondarev/intelligence.trade.system/issues/197) реализована в [PR #233](https://github.com/vbondarev/intelligence.trade.system/pull/233). Модуль страницы позиции и Lightweight Charts исключены из начальной загрузки `/app` и загружаются при открытии страницы позиции. Проверены прямой URL, ожидание, ошибка импорта, ручное восстановление и сохранение пользовательского фокуса. Условия приёмки G-08, G-09 и релиза сохраняются.

**Промежуточный результат G-06 / PR-3 (Issue #202, [PR #208](https://github.com/vbondarev/intelligence.trade.system/pull/208)).** Реализованы application-level согласование приватных WS-наблюдений с REST, persisted PostgreSQL REST ordering evidence, versioned `RecoveryRequestEpoch`, generation/recovery fencing, биржевые cursors, атомарное сохранение доменного состояния и outbox и тесты PostgreSQL на порядок, восстановление, clock skew и конкурентные сценарии. Результаты exact-head CI и решение Human Merge Gate для PR-3 фиксируются в PR #208, а не в дорожной карте. **PR-3 не запускает realtime worker:** автоматическое получение и доставка WS-наблюдений в эксплуатационном контуре и полный G-06 остаются следующими работами. Follow-up: [#209](https://github.com/vbondarev/intelligence.trade.system/issues/209) (история позиций), [#210](https://github.com/vbondarev/intelligence.trade.system/issues/210) (SQL Balance evidence), [#211](https://github.com/vbondarev/intelligence.trade.system/issues/211) (несмежные REST-окна), [#212](https://github.com/vbondarev/intelligence.trade.system/issues/212) и [#213](https://github.com/vbondarev/intelligence.trade.system/issues/213) (корректность при утрате evidence). #209 устранён PR #216, #210 — PR #217, #211 — PR #218, #212 — PR #214, #213 — PR #215; все follow-up PR вошли в `develop`. Issue #202 остаётся задачей всего G-06, даже после слияния отдельных follow-up PR.

**Исправление риска #212:** [PR #214](https://github.com/vbondarev/intelligence.trade.system/pull/214) вошёл в `develop` и устранил возможность прямого применения задержанного WS после scoped REST при потере ordering evidence: per-position cursor сохраняет `PositionId` и CAS-версию последней позиции, записанной direct WS; иной источник состояния подтверждается подходящим REST evidence либо свежим scoped REST. Добавлены аддитивная PostgreSQL migration и regression tests, включая проверку неизменности `PositionChange` и outbox при отклонённом WS.

**Завершённый follow-up #213:** после появления account-level REST watermark открытие пустого слота требует свежего scoped REST confirmation, даже если WS timestamp позже watermark; утрата interval evidence не доказывает новизну события. Исправление принято в PR #215 и находится в `develop`. Это не завершает G-06: realtime worker и остальные результаты этапа остаются вне данного follow-up.

**Завершённая реализация G-06 / PR-4 (Issue #202, [PR #219](https://github.com/vbondarev/intelligence.trade.system/pull/219), включая Issue #205).** Реализованы автоматическое обнаружение поддерживаемых Bybit-аккаунтов и supervisor долгоживущих приватных providers, generation fencing при ротации credentials и отключении аккаунта, начальная и обязательная восстановительная REST-сверка, ограниченная последовательная обработка наблюдений, heartbeat, обработка reconnect и остановка. Обеспечены надёжное подтверждение транспортных сигналов при PostgreSQL/CAS-ошибках и версия состояния подключения для защиты от конкурентных callbacks; non-retryable ошибки подписки не вызывают бессмысленные повторы до изменения credentials. По Issue #205 добавлен управляемый provider lifecycle фоновый цикл актуализации settlement metadata с TTL, объединением запросов по неизвестным инструментам, ограничением частоты REST-запросов и сохранением последнего полностью подтверждённого снимка при сбоях. Новая телеметрия зарегистрирована в OpenTelemetry. Исправления сопровождаются unit- и PostgreSQL integration-тестами, в том числе регрессиями для recovery, generation fencing и heartbeat. **Это завершает PR-4, но не весь G-06:** рыночная оценка, остальные требования и следующие PR остаются в плане.

**Завершённая реализация G-06 / PR-5 (Issue #202, [PR #220](https://github.com/vbondarev/intelligence.trade.system/pull/220)).** Реализованы публичный Bybit Linear ticker provider, общая подписка на инструмент, обработка snapshot/delta без сброса подтверждённого значения при отсутствии `markPrice`, ограниченная буферизация последних наблюдений и монотонный PostgreSQL upsert с интервалом сохранения не чаще одного раза в 2 секунды на инструмент. Добавлена независимая read-time оценка открытых поддерживаемых позиций с `Fresh`, `Partial`, `Stale`, `Unknown`, `NotApplicable`, порогом свежести 5 секунд и расчётом `indicativePositionValue` в подтверждённом активе расчёта USDT/USDC. Биржевые значения позиции, `LastObservedAt`, lifecycle, outbox и evaluation не изменяются. Подтверждены исправления ER-06, ER-07, ER-08: защищённая деградация при неподтверждённом закрытии или неопределённом первоначальном создании публичной подписки, отсутствие повторного подключения в том же процессе до достоверного освобождения ресурса и защита от поздних callbacks. Покрытие включает адаптер Bybit, конкурентные проверки и PostgreSQL integration tests. **PR-5 завершает свою часть G-06, но не Issue #202:** публикация `marketValuation` в REST v1, телеметрия, эксплуатационные инструкции, синтетическая REST-visible проверка и остальные итоговые критерии остаются в PR-6; реальное измерение AC-12 по p95 вынесено в [Issue #222](https://github.com/vbondarev/intelligence.trade.system/issues/222).

**Завершающая реализация G-06 / PR-6 (Issue #202, [PR #221](https://github.com/vbondarev/intelligence.trade.system/pull/221)).** Добавлены независимые REST v1-состояния приватного наблюдения, фактической и рыночной свежести, read-time оценка позиции, расширенная телеметрия, безопасная диагностика пропусков и восстановления, synthetic REST-visible проверка, доказательства AC-13, контрактные и регрессионные тесты. При нарушении подтверждённости состава портфеля исключено ложное fresh/notApplicable. Полная REST-сверка остаётся основным механизмом reconciliation/recovery; автоматическая evaluation не запускается. Документация подготовлена к целевому состоянию после успешного merge PR #221. Эксплуатационный p95 остаётся DEFERRED / NOT_VERIFIED в Issue #222.

**Завершённая и проверенная реализация G-07 (Issue #223, [PR #224](https://github.com/vbondarev/intelligence.trade.system/pull/224); слит в `develop`).** Реализован защищённый browser-facing SignalR через BFF, связанный с действующей server-side session и проверенной пользовательской идентичностью. BFF подключается к API с server-side Bearer и передаёт четыре существующих события v1 без изменения их контрактов; `bff.realtime.ready` инициирует REST recovery. React автоматически обновляет открытые списки подключений и позиций, account-scoped портфель, карточку позиции, сохранённую оценку и раскрытую историю. Для reconnect, logout и смены пользователя реализованы безопасный lifecycle, ограниченные повторные попытки и защита от гонок `start/stop`. Сохранены действующие фильтры, изоляция асинхронных ответов и cursor pagination. Отдельно отображаются признаки фактической свежести и производной рыночной оценки G-06. Full-stack E2E подтверждает путь от сохранённого backend-изменения через transactional outbox, API SignalR и BFF до REST-восстановления Web, включая пропущенное при разрыве событие. Скрытая синхронизация, автоматическая evaluation, торговые операции и изменение Bybit ingress не вводились. Этап G остаётся в работе до G-08 и G-09; эксплуатационное подтверждение AC-12 из G-06 остаётся за Issue #222.

**Частичная реализация G-08.** [PR #227](https://github.com/vbondarev/intelligence.trade.system/pull/227) слит в `develop` 21 ноября 2026 года коммитом `822d6b9a213ffa54a8f022d96489e0aa074e3f37`. Приёмка G-08 / #225 остаётся `BLOCKED_BY_VERIFICATION`. Все IMP-01–IMP-07 и их критерии сохраняются. IMP-07, релиз и закрытие #225 заблокированы до PASS обязательного Windows WebKit gate в [#226](https://github.com/vbondarev/intelligence.trade.system/issues/226) и выполнения остальных критериев приёмки. Доказательства и границы проверок приведены в [аудите G-08](docs/testing/g08-acceptance-audit.md).

**Клавиатурная пагинация истории позиции — ✅ Завершено.** [PR #232](https://github.com/vbondarev/intelligence.trade.system/pull/232) сохраняет фокус при загрузке и повторе продолжения истории. Клавиатурная регрессия подтверждает результат в Chromium и mobile WebKit. Приёмка #225 остаётся `BLOCKED_BY_VERIFICATION` до PASS по #226 и выполнения остальных критериев IMP‑07.

**Доступность карточки позиции и проверка входа.** [PR #330](https://github.com/vbondarev/intelligence.trade.system/pull/330) исправляет подсказку «Оценить позицию» при загрузке и ответе `503` и сохраняет закрытие меню графика первым Escape. Проверены нативное автозаполнение Identity и доступность графика в границах #321. Доказательства приведены в [аудите G‑08](docs/testing/g08-acceptance-audit.md) и [матрице WCAG](docs/testing/g08-wcag22-aa-matrix.md). Итоговая приёмка G‑08 остаётся `BLOCKED_BY_VERIFICATION` до прохождения обязательной Windows WebKit HTTPS-проверки и выполнения оставшихся условий IMP‑07. [Задача #226](https://github.com/vbondarev/intelligence.trade.system/issues/226)

**Частичная реализация G-09.** [PR #229](https://github.com/vbondarev/intelligence.trade.system/pull/229) вводит общие токены и состояния React, обработку ошибок по HTTP-статусам и машинным кодам, согласованное оформление формы входа Identity и защиту от устаревших отказов доступа. Issue #228 закрыта после слияния PR #229. Остаток проверки AC‑07 ведётся в [#230](https://github.com/vbondarev/intelligence.trade.system/issues/230). На сборке по Amendment 3 NVDA с автоматическим Say All дважды объявил «Войти снова». На `6dfbd25` повторно подтверждён браузерный фокус при истечении сессии. Однократное объявление NVDA остаётся неподтверждённым. В Windows mobile WebKit сохраняется `FAIL` по [#226](https://github.com/vbondarev/intelligence.trade.system/issues/226). Условия приёмки и релиза действуют согласно [Amendment 2](https://github.com/vbondarev/intelligence.trade.system/issues/228#issuecomment-7069306806) и [Amendment 3](https://github.com/vbondarev/intelligence.trade.system/issues/228#issuecomment-7080146360).

Исправление сценария истечения сессии по [#230](https://github.com/vbondarev/intelligence.trade.system/issues/230) входит в [PR #231](https://github.com/vbondarev/intelligence.trade.system/pull/231). [Протокол проверки](docs/testing/g09-session-expiry-nvda.md) подтверждает устойчивость диалога, фокус и Enter. Для недопустимого `returnUrl` повторный вход использует `/app`. Владелец принял два наблюдения по речи по [Amendment v1.1](https://github.com/vbondarev/intelligence.trade.system/issues/230#issuecomment-7106128763). Повторная матрица имеет статус `PAUSED_BY_OWNER` и не блокирует слияние PR #231 по [Amendment v1.3](https://github.com/vbondarev/intelligence.trade.system/issues/230#issuecomment-7108566111). Полного `PASS` NVDA нет. IMP‑05 остаётся частичным, пока действует [#226](https://github.com/vbondarev/intelligence.trade.system/issues/226).

**Выполнение G-09 по Approved Plan**

| Шаг | Содержание | Статус |
|---|---|---|
| G-09 / IMP-01 | Общий разбор HTTP | ✅ Завершено |
| G-09 / IMP-02 | Общие состояния и обработка действий | ✅ Завершено |
| G-09 / IMP-03 | Отложенные ошибки чтения и доступ | ✅ Завершено |
| G-09 / IMP-04 | Согласование входа Identity | ✅ Завершено |
| G-09 / IMP-05 | Приёмочные проверки и документация | 🟡 Частично |
| G-09 / IMP-05 · #230 | Реализация исправления диалога истечения сессии и автоматические регрессии ([PR #231](https://github.com/vbondarev/intelligence.trade.system/pull/231)) | ✅ Завершено |

При следующем Discovery из очереди исключаются шаги со статусом `✅ Завершено`. Открытый остаток этапа G — приёмка G‑08 и G‑09.

#### Параллельное направление G-AUTH — внешняя аутентификация

Архитектура направления зафиксирована в [ADR-0005](docs/adr/0005-external-authentication-providers.md). G-AUTH развивается параллельно основному пользовательскому потоку этапа G, не является prerequisite для G-04 — G-09 и не меняет следующий обязательный шаг — G-08.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| G-AUTH-01 | Реализовать расширяемую внешнюю аутентификацию | ⬜ | Identity поддерживает provider-agnostic external login с единым `ApplicationUser`/`sub`; подключены Google, Microsoft, Yandex и GitHub; account linking не выполняется автоматически по email; provider secrets отделены от runtime enablement |
| G-AUTH-02 | Реализовать административное Web-управление провайдерами | ⬜ | Уполномоченный пользователь может управлять `Enabled` и `AllowNewUsers` через permission-based authorization; конкретные Web/BFF contracts определяются в отдельной задаче |
| G-AUTH-03 | Интегрировать ЕСИА | ⬜ | ЕСИА подключена как специализированный external authentication provider без изменения внутреннего `ApplicationUser`/OpenIddict `sub`/Domain `UserId` contract |

Результат этапов C, D, F и G: готова панель портфеля, работающая только с чтением биржевых данных. Web остаётся read-only; при исправном realtime-наблюдении фактические изменения биржевого аккаунта и позиций автоматически доходят до backend и открытого Web без ручной синхронизации; REST остаётся путём восстановления актуального состояния и source of truth для клиента; ручная синхронизация сохраняется как recovery/reconciliation операция; интеллектуальная повторная оценка остаётся этапом H.

### Этап H. Реализовать непрерывное интеллектуальное сопровождение

Статус этапа: ✅ Завершено в целевом состоянии после успешного слияния поставки [Issue #346](https://github.com/vbondarev/intelligence.trade.system/issues/346) в `develop`. H-01–H-05 уже доставлены. Следующий пункт основной очереди — I-01.

Цель: перейти от актуального фактического состояния, которое обеспечивает этап G, к непрерывному интеллектуальному сопровождению активных позиций. Этап H начинается после появления актуального realtime account/position state и не отвечает за получение фактических изменений с биржи. Он также не планирует повторно события открытия, изменения и закрытия позиции: этот foundation уже предоставляют D-06 и F-07, а H добавляет поверх него смысловые события сопровождения.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| H-01 | Добавить фоновые задания повторной оценки | ✅ | Для каждой активной позиции известно время последней и следующей проверки |
| H-02 | Определить триггеры, частоту и условия повторной оценки | ✅ Завершено | Решение о повторной оценке учитывает изменения фактического состояния, риск, волатильность, свежесть, validity/reevaluation conditions и ограничения Bybit; есть fallback scheduling; полный анализ не запускается без необходимости |
| H-03 | Сравнивать новую оценку с предыдущей | ✅ Завершено | Выделяются только существенные изменения, а не каждое движение цены |
| H-04 | Публиковать события сопровождения и расширить timeline соответствующими событиями | ✅ Завершено | Поддержаны изменение рекомендации, тренда, уровня, OI/funding, портфельного риска и приближение к ликвидации; значимые market-monitoring events становятся доступны в position timeline без изменения базового F-06 контракта |
| H-05 | Обеспечить идемпотентность и наблюдаемость заданий | ✅ Завершено | Повтор или перехват задания не дублирует сохранённый результат; для попыток доступны задержка, длительность и исход с различением отказа и потери подтверждения коммита |
| H-06 | Обеспечить отказоустойчивость доставки application events | ✅ Завершено | Автоматические повторы ограничены, terminal failure сохраняется. Причинный порядок lifecycle-событий сохраняется между пачками и worker. Сбой виден в диагностике, адресное восстановление использует исходный EventId с at-least-once semantics |

### Этап I. Добавить уведомления и объяснения

Статус этапа: 🟡 Публичный Telegram-обзор существует; уведомления о позициях не начаты.

Принцип: по умолчанию система молчит и уведомляет только при существенном изменении.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| I-01 | Добавить надёжную очередь исходящих уведомлений | ⬜ | Событие не теряется при временной ошибке Telegram |
| I-02 | Отправлять только важные события позиции | ⬜ | Уведомляются Close, Reduce, слом сценария, рост риска, опасная ликвидация и критический stale |
| I-03 | Добавить дедупликацию, задержку объединения событий и паузу между уведомлениями | ⬜ | Повтор одного состояния не создаёт спам |
| I-04 | Добавить ссылку на позицию и пользовательские настройки | ⬜ | Пользователь выбирает классы уведомлений и может открыть соответствующую страницу в Web |
| I-05 | Создать генератор человекочитаемых объяснений | ⬜ | Объяснение строится только из оценки, рекомендации и кодов причин |
| I-06 | Сделать ИИ необязательным | ⬜ | При недоступном ИИ рекомендации продолжают формироваться и отображаться через детерминированный шаблон |
| I-07 | Определить пользовательскую семантику acknowledge/dismiss рекомендаций перед публикацией write API | ⬜ | Зафиксировано, как acknowledge/dismiss влияют на current recommendation, повторное появление одинакового решения, snooze/notification UX и историю; только после этого добавляются соответствующие API-команды |
| I-08 | Сохранить BTC Daily Check как отдельный публичный сценарий до решения о его миграции | ✅ | Существующая OpenClaw-цепочка совместима с `llm-payload` 1.0, не зависит от пользовательских позиций и не ограничивает развитие основного продукта |

Результат этапов H и I: система непрерывно сопровождает позиции, а важные изменения приходят в Telegram без повторного спама.

### Этап J. Измерять качество рекомендаций

Статус этапа: ⬜ Не начат; вне первого MVP, но обязателен до исполнения сделок.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| J-01 | Сохранять рекомендацию, исходную оценку и идентичность политики | ⬜ | Любое решение воспроизводится по входным данным, версии и hash применённого `PolicyDefinition` |
| J-02 | Сохранять последующее движение рынка и позиции | ⬜ | Доступны фактические результаты после рекомендации |
| J-03 | Определить окна и правила оценки | ⬜ | Для каждого действия задан проверяемый критерий успеха или ошибки |
| J-04 | Рассчитывать качество по типам решений | ⬜ | Отдельно оцениваются Hold, Watch, Reduce, Close, защита прибыли, DoNotAdd и AddAllowed |
| J-05 | Проверять калибровку уверенности | ⬜ | Заявленная уверенность сравнивается с фактической точностью |
| J-06 | Сравнивать версии правил и моделей | ⬜ | Новую версию конфигурации политики, декларативных правил или модели можно проверить в теневом режиме и сопоставить с предыдущей |
| J-07 | Добавить отчёты качества | ⬜ | Видны выборка, период, версия правил, ошибки и ограничения интерпретации |

### Этап K. Переосмыслить OpenClaw и расширить ИИ-анализ

Статус этапа: 🔵 Вне первого MVP.

Принцип: OpenClaw является необязательным агентным контуром. Backend сохраняет окончательное детерминированное решение, правила риска и работоспособность продукта при полном отключении ИИ.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| K-01 | Определить роль OpenClaw и границы агентного контура | ⬜ | Зафиксировано, какие задачи выполняют backend и OpenClaw, какие данные доступны агентам и какие решения им запрещено изменять |
| K-02 | Зафиксировать контракты агентных отчётов | ⬜ | Для каждого отчёта определены схема, свежесть, уверенность, версия и поведение при отсутствии данных |
| K-03 | Адаптировать технического агента к контексту позиции | ⬜ | Агент анализирует готовые данные позиции и рынка, не обращаясь к внутреннему состоянию напрямую |
| K-04 | Добавить агентов внешних источников | ⬜ | Новости, макроэкономика, социальные и при необходимости on-chain данные представлены отдельными формализованными отчётами |
| K-05 | Создать синтезатор позиции | ⬜ | Он сопоставляет конфликтующие сигналы, но не обходит ограничения риска и рекомендацию backend |
| K-06 | Сохранять входы, версии моделей, результаты и стоимость | ⬜ | Любой результат ИИ можно проверить, аудировать и сопоставить с использованными данными |
| K-07 | Ограничить частоту и стоимость ИИ-запросов | ⬜ | OpenClaw запускается только для существенных событий или по явному запросу пользователя |
| K-08 | Добавить контрактные и сквозные тесты агентного контура | ⬜ | Проверяется путь от данных позиции до объяснения без реальной публикации; отказ OpenClaw не нарушает работу основного продукта |

### Этап L. Подготовить систему к эксплуатации

Статус этапа: 🟡 Есть общий фундамент OpenTelemetry, адреса проверки состояния и базовые CI quality gates. Минимальная безопасность аккаунтов реализована раньше на этапе C; здесь завершается эксплуатационная готовность всей цепочки. Задачи L-01 — L-05 выполняются параллельно продуктовым этапам и обязательны до пилотного запуска с реальными пользователями.

| Код | Задача | Статус | Критерий завершения |
|---|---|---|---|
| L-01 | Добавить сквозные структурированные журналы с correlation и business context | ⬜ | Ключевые пользовательские и фоновые workflow прослеживаются по `TraceId`/correlation и применимым `UserId`, `ExchangeAccountId`, `PositionId`, `AssessmentId`, `RecommendationId`, `EventId`; expected/unexpected failures различимы, unexpected exceptions сохраняют diagnostics/stack trace, секреты и credential/token material не попадают в журналы |
| L-02 | Добавить сквозную трассировку, метрики и централизованный operational telemetry contour | ⬜ | Синхронизация, evaluation, recommendation и фоновые workflow имеют duration/count/failure/outcome metrics и end-to-end traces; logs/metrics/traces централизованно собираются, хранятся и ищутся, есть минимальные operational dashboards и определены sampling/retention policy без привязки ROADMAP к конкретному vendor |
| L-03 | Расширить проверки состояния PostgreSQL, Bybit, background sync и outbox | ⬜ | Явно различимы liveness, readiness и degraded dependency state; определена operational semantics PostgreSQL, Bybit, freshness/worker state синхронизации и outbox backlog/oldest pending age без автоматического приравнивания временного Bybit outage к полной неготовности API |
| L-04 | Добавить rate limiting, retry, circuit breaker и классификацию transient failures | ⬜ | Ограничения и временные infrastructure failures отличимы от programming/internal errors и не создают uncontrolled retry cascade |
| L-05 | Описать резервное копирование, восстановление и ротацию секретов | ⬜ | Процедуры проверены на тестовом окружении |
| L-06 | Выполнить нагрузочные и отказоустойчивые испытания | ⬜ | Проверены деградация Bybit, БД, SignalR, Telegram и ИИ |
| L-07 | Добавить эксплуатационные оповещения | ⬜ | Автоматически обнаруживаются как минимум рост HTTP 5xx, p95/p99 latency, недоступность PostgreSQL, Bybit failures/rate limiting, stale/failed sync, scheduler lag, outbox backlog/delivery/terminal failures, evaluation failures и критически устаревшие данные без ручного просмотра журналов |
| L-08 | Удалить оставшиеся временные проекты и контракты | ⬜ | Нет неиспользуемых AI-контрактов |

### Этап M. Расширить продукт

Статус этапа: 🔵 Вне первого MVP.

Возможные направления после проверки основной ценности:

- Binance, OKX и другие биржи;
- spot и другие типы инструментов;
- общий cross-account portfolio read model;
- расширенная портфельная аналитика и корреляции;
- correlation model для cross-position/asset risk;
- поиск новых торговых возможностей;
- торговый журнал;
- пользовательские стратегии и профили риска;
- мобильное приложение;
- дополнительные каналы уведомлений.

### Этап N. Перейти к контролируемому исполнению сделок

Статус этапа: 🔵 Вне первого MVP. Этап запрещено начинать до получения достаточной статистики на этапе J.

Последовательность:

1. Журнал решений пользователя.
2. Имитационная торговля.
3. Испытания через Bybit testnet.
4. Независимый валидатор риска и аварийная остановка.
5. Полуавтоматическое исполнение только с явным подтверждением пользователя в Web или Telegram.
6. Ограниченные операции: сокращение, закрытие, изменение stop-loss/take-profit и только затем ограниченное добавление.
7. Полный аудит всех команд и результатов биржи.
8. Автоматическое исполнение рассматривать лишь после отдельного решения о качестве, ответственности и рисках.

## 6. Рекомендуемая очередь ближайших PR

| Очередь | Предлагаемый PR | Связанные задачи |
|---:|---|---|
| 1 | Завершить приёмку G‑08 и G‑09 | G-08 — G-09 |
| 2 | Добавить Telegram-уведомления и детерминированные объяснения | I-01 — I-08 |
| 3 | Подготовить пилотную эксплуатацию и операционные процедуры | L-01 — L-07 |
| 4 | Добавить сбор фактических результатов и метрики качества | J-01 — J-07 |
| 5 | Завершить удаление временных компонентов после перевода всех потребителей | L-08 |

G-AUTH-01 — G-AUTH-03 являются параллельным направлением и могут реализовываться независимо от основной очереди, если не создают конфликт с текущим обязательным шагом; они не становятся prerequisite для G-04 — G-09.

Этапы A–F, Tech-G01 — Tech-G13 и G-01 — G-07 завершены. Реализация G-09 выполнена. Приёмка G-08 и G-09 остаётся открытой. Приёмка G-08 и G-09 ведётся отдельно от поставки H-01–H-06 в `develop`. Windows WebKit HTTPS gate по [#226](https://github.com/vbondarev/intelligence.trade.system/issues/226) сохраняется для итоговой приёмки G-08/G-09 и релиза. Последовательность дальнейших этапов не меняется. OpenAPI/API tests обновляются в каждом PR, затрагивающем публичный контракт; SignalR event names/payload schemas дополнительно фиксируются отдельными realtime serialization/approval tests. Существующий BTC Daily Check остаётся изолированным публичным сценарием. Переосмысление OpenClaw, расширение агентного контура и его автоматические сквозные тесты перенесены на этап K после проверки первого MVP. Этап N не начинается до накопления статистики J.

## 7. Граница первого MVP

Первый MVP считается завершённым, когда пользователь может:

1. Войти в систему.
2. Подключить Bybit-аккаунт с правами только на чтение, проверить его и при необходимости безопасно заменить credentials без потери идентичности подключения.
3. Увидеть актуальный account-scoped баланс/портфель и все открытые позиции в адаптивном веб-интерфейсе: при исправном realtime-наблюдении фактические изменения аккаунта и позиций отражаются автоматически, без обязательной ручной синхронизации в нормальном сценарии, а если актуальность наблюдения не подтверждается, состояние явно показывается как degraded/stale и не считается молча свежим. Ручная синхронизация остаётся доступной как recovery/reconciliation операция.
4. Открыть карточку позиции и увидеть её состояние, рыночный контекст, график, риск и свежесть данных.
5. Получить согласованный evaluation: детерминированную оценку и рекомендацию с понятными причинами, сроком действия/свежестью и отдельным решением, допустимо ли увеличивать риск.
6. Просмотреть единый timeline существенных изменений позиции, оценок и рекомендаций.
7. Оставить систему наблюдать за позицией без постоянно открытого веб-интерфейса.
8. Получить в Telegram критическое уведомление без повторного спама.
9. Продолжить использовать действующий BTC Daily Check.
10. Использовать систему в пилоте с журналами, метриками, проверками зависимостей и процедурами защиты секретов.

В MVP не входят:

- автоматическое открытие, закрытие или усреднение;
- запись торговых ключей с правами исполнения;
- безусловная рекомендация увеличивать убыточную позицию;
- зависимость торгового решения от доступности ИИ;
- общий cross-account portfolio и расширенная межаккаунтная аналитика;
- расширенный анализ новостей, макроэкономики, социальных сетей и on-chain данных;
- расширенная correlation model и количественная оптимизация portfolio risk;
- количественная оптимизация правил на накопленной статистике;
- мобильные нативные и VR-клиенты;
- поддержка нескольких бирж.

## 8. Общий критерий готовности задачи

Задача переводится в статус «Завершено», только если:

1. Код находится в `develop` после слияния PR.
2. Сборка и все затронутые тесты проходят.
3. Для нового поведения добавлены модульные, интеграционные или контрактные тесты.
4. Не нарушены направления зависимостей.
5. Изменения публичных контрактов совместимы либо версионированы.
6. Секреты и приватные данные не попадают в журналы и ответы.
7. `README.md` и `ROADMAP.md` обновлены при изменении фактического состояния этапов или архитектуры; применимые `AGENTS.md` также обновлены, если изменение делает их долговечные инструкции неверными или неполными.
8. Если изменение затрагивает `llm-payload` 1.0, совместимость с BTC Daily Check проверена либо принято и зафиксировано отдельное решение о миграции.
9. Если изменение затрагивает формирование рекомендаций, версия и hash применяемого `PolicyDefinition` сохраняются для воспроизводимости, а критические safety-инварианты не могут быть отключены внешней конфигурацией.
10. Если изменение затрагивает user-facing API или SignalR contract этапа F, соответствующие OpenAPI/API/realtime contract tests обновлены в том же PR; для SignalR отдельно зафиксированы client-facing event names и serialized payload schemas через serialization/approval tests; финальная задача F-08 не заменяет эту обязанность.

## 9. Правила ведения дорожной карты

После каждого слитого PR:

1. Проверить фактический результат в `develop`.
2. Изменить статусы только подтверждённых задач.
3. Добавить номер PR и коммит в журнал изменений.
4. Зафиксировать новые решения, риски и переносы задач.
5. Выбрать один следующий PR из ближайшей очереди.
6. Не считать архитектурную заготовку завершённой пользовательской возможностью.
7. Обновить дату, текущий активный этап и ссылки на связанные Issue/PR.
8. Если изменилось направление продукта, сначала обновить этот документ, затем код.

## Future Product Directions

Текущий ROADMAP не исчерпывает долгосрочное Product Vision. Отдельно исследуются и концептуально развиваются следующие направления:

- Trading Journal и Journal analytics;
- Market Screener и сохранённые скринеры;
- AI Explanation, AI Copilot, AI Trading Coach, Context Synthesis и AI Research;
- Social / Strategy Intelligence, включая Follow Trader, Shadow Copy и внутреннее Copy Trading;
- профили и подписки на торговые стратегии;
- наблюдение и анализ внешних торговых ботов, включая возможную интеграцию с GinArea;
- подготовка торговых действий и контролируемое исполнение;
- Controlled Agentic Trading после накопления достаточной статистики качества и появления строгих risk gates.

Полный каталог и степень зрелости этих возможностей фиксируются в [Capability Map](docs/product/capability-map.md), а продуктовые термины и пользовательские сценарии — в [Product Concepts](docs/product/concepts.md) и [Product Scenarios](docs/product/scenarios.md).

Порядок перечисления в этом разделе и в Capability Map **не является порядком реализации**. Перевод Idea / Research / Concept в ROADMAP, GitHub Issue или implementation требует отдельного human decision.

---

## 10. Журнал изменений

| Дата | Версия | Изменение |
|---|---|---|
| 2026-12-08 | 3.88 | Подготовлено целевое состояние после успешного слияния [H-06 (#346)](https://github.com/vbondarev/intelligence.trade.system/issues/346) в `develop`. Outbox ограничивает автоматические повторы, сохраняет terminal failure и локальный порядок lifecycle-событий. Оператор может найти сбой и возобновить доставку с исходным EventId. Этап H завершён в целевом состоянии, следующий пункт основной очереди — I-01. |
| 2026-12-08 | 3.87 | Подготовлено целевое состояние для H-05 ([#341](https://github.com/vbondarev/intelligence.trade.system/issues/341)). Фоновые переоценки используют общую аренду и атомарное завершение расписания. Для плановых и досрочных попыток доступны диагностические сигналы времени и исхода, включая потерю подтверждения коммита. Этап H в работе, следующий пункт — H-06. |
| 2026-12-08 | 3.86 | Подготовлено целевое состояние после успешного слияния [PR #339](https://github.com/vbondarev/intelligence.trade.system/pull/339) в `develop`. H-04 ([#338](https://github.com/vbondarev/intelligence.trade.system/issues/338)) добавляет события сопровождения после успешной оценки и их отображение в истории позиции. API включает новый тип по явному `type=monitoring` и сохраняет прежнее поведение базового контракта F-06. Этап H в работе, следующий пункт — H-05. |
| 2026-12-07 | 3.85 | Подготовлено целевое состояние после слияния поставки [H-03 (#336)](https://github.com/vbondarev/intelligence.trade.system/issues/336) в `develop`. Backend сохраняет сравнение с предыдущей успешной оценкой по рекомендации, тренду H4, уровням, портфельному риску и ликвидации. Этап H в работе, следующий пункт — H-04. |
| 2026-12-07 | 3.84 | Подготовлено целевое состояние после слияния [PR #334](https://github.com/vbondarev/intelligence.trade.system/pull/334) в `develop`. H-02 ([#332](https://github.com/vbondarev/intelligence.trade.system/issues/332)) добавляет досрочную оценку по фактическим, портфельным, рыночным сигналам и сроку рекомендации с резервом H-01. Рыночные триггеры используют сохранённую mark price Bybit Linear USDT/USDC. Этап H в работе, следующий пункт — H-03. |
| 2026-12-05 | 3.83 | Подготовлено целевое состояние после слияния [PR #331](https://github.com/vbondarev/intelligence.trade.system/pull/331) в `develop`. H-01 ([#329](https://github.com/vbondarev/intelligence.trade.system/issues/329)) завершён. Этап H в работе, следующий пункт — H-02. Приёмка G-08 и G-09 ведётся отдельно. |
| 2026-11-24 | 3.82 | Подготовлено целевое состояние после слияния [PR #234](https://github.com/vbondarev/intelligence.trade.system/pull/234) в `develop`. Выполнена отдельная задача [#186](https://github.com/vbondarev/intelligence.trade.system/issues/186) по ограничению JSON-тела запросов BFF для управления подключениями. Проверенная база PR — `develop` @ `489cc0252d83ec140953d372c238cd296de52786`. Условия приёмки G-08, G-09 и релиза сохраняются. |
| 2026-11-24 | 3.81 | Подготовлено целевое состояние после слияния [PR #233](https://github.com/vbondarev/intelligence.trade.system/pull/233) в `develop`. Завершена оптимизация начальной загрузки страницы позиции по [#197](https://github.com/vbondarev/intelligence.trade.system/issues/197). Проверенная база PR — `develop` @ `1a9141a5386c6404ce3197925b2d4bb3cd3a4e53`. Условия приёмки G-08, G-09 и релиза сохраняются. |
| 2026-11-24 | 3.80 | Подготовлено целевое состояние G‑08 после слияния PR #232. Завершена проверяемая часть по клавиатурной пагинации истории. Условия приёмки #225, #226 и релиза сохраняются. |
| 2026-11-23 | 3.79 | Отражены целевое состояние исправления истечения сессии в PR #231, закрытие #228, остаток AC‑07 в #230 и статус `PAUSED_BY_OWNER`. Условие #226 сохраняется. |
| 2026-11-23 | 3.78 | Выделены завершённые шаги реализации G-09. Зафиксированы результаты RR‑03 и RR‑04, открытая приёмка G‑08/G‑09 и сохранение условий релиза. |
| 2026-11-22 | 3.77 | Отражены реализация G-09 в PR #229, открытая приёмка #228 и факт слияния PR #227. Сохранены условия AC‑07, #226 и релиза. |
| 2026-11-22 | 3.76 | Реализация G-09 по #228 подготовлена к Draft PR. Amendments разрешают работу до завершения приёмки G-08 и публикацию Draft PR с известным результатом FAIL в Windows mobile WebKit. Условия приёмки #226 и релиза сохраняются. |
| 2026-11-20 | 3.75 | Уточнён факт слияния PR #224 и закрытия #223. Подготовлено целевое состояние для раннего слияния PR #227 в `develop`: G-08 выполнен частично, этап G остаётся в работе. Статус приёмки #225 — `BLOCKED_BY_VERIFICATION`. IMP-07, релиз и закрытие #225 требуют PASS обязательного Windows WebKit gate в #226 и выполнения остальных критериев. |
| 2026-11-12 | 3.74 | По решению владельца G-07 / Issue #223 / PR #224 признан завершённым по реализации и проверкам до ручного слияния. Independent Re-review: `REVIEW_PASSED`; RR-01/RR-02 закрыты по действующему Base Plan и трём trusted Amendments. Exact-head CI #43094745697, attempt 3: SUCCESS (backend, frontend, Docker/E2E, `ci-gate`). Отмечено, что в attempt 2 на том же SHA один раз возник TimeoutException ранее существовавшего G-06 PostgreSQL realtime recovery test; первопричина не установлена и не объявлена исправленной. NuGet-зависимости не обновляются до отдельного этапа .NET 10 → .NET 11. G-08/G-09 остаются впереди, AC-12 G-06 / Issue #222 — `DEFERRED / NOT_VERIFIED`. PR и Issue не объявлены слитыми/закрытыми; Human Merge Gate и post-merge проверки остаются отдельными событиями. |
| 2026-11-11 | 3.73 | Подготовлено целевое состояние документации после успешного слияния Issue #223 / PR #224: G-07 отражён как завершённая защищённая browser SignalR/BFF интеграция с REST invalidation/recovery, безопасным lifecycle, изоляцией пользовательских данных, индикацией свежести и full-stack E2E через PostgreSQL/outbox/SignalR. Следующий обязательный шаг — G-08; этап G остаётся в работе до G-08 и G-09. AC-12 серверного G-06 сохраняет `DEFERRED / NOT_VERIFIED` в Issue #222. Подготовка документации не означает, что PR #224 уже слит, Issue #223 закрыт или post-merge проверки выполнены. |
| 2026-11-08 | 3.72 | Подготовлено целевое состояние документации G-06 после успешного слияния PR #221 / Issue #202: аддитивные REST v1-состояния, телеметрия, synthetic REST-visible проверка и регрессии отражены как завершённая серверная часть G-06; следующим шагом определён G-07. Этап G остаётся в работе. AC-12 сохраняет DEFERRED / NOT_VERIFIED → Issue #222; реальный p95 не подтверждён. Подготовка документации не означает, что merge выполнен или Issue закрыт. |
| 2026-11-05 | 3.71 | По согласованному Human Decision Issue #202 эксплуатационная проверка AC-12 (реальный Bybit p95 ≤ 5 секунд) перенесена в [Issue #222](https://github.com/vbondarev/intelligence.trade.system/issues/222), без изменения SLO и требований AC-13/REST recovery. [PR #221](https://github.com/vbondarev/intelligence.trade.system/pull/221) остаётся Draft, G-06 не объявляется завершённым, AC-12 имеет статус `DEFERRED / NOT_VERIFIED`. Остальные критерии принимаются по обновлённому WHAT/HOW (Amendment v1.2). |
| 2026-11-02 | 3.70 | Подготовлено целевое состояние документации после слияния G-06 / PR-5 ([PR #220](https://github.com/vbondarev/intelligence.trade.system/pull/220), Issue #202). Завершена независимая серверная рыночная оценка Bybit Linear с общей публичной подпиской, монотонным сохранением цены, read-time freshness и защищённой деградацией при неопределённом закрытии/создании подписки. G-06 отражён как частично реализованный; PR-6, итоговая приёмка Issue и следующий G-07 остаются впереди. Эта запись фиксирует подготовленное состояние, а не утверждает, что Merge уже состоялся. |
| 2026-10-31 | 3.69 | Реализован и проверен G-06 / PR-4 в [PR #219](https://github.com/vbondarev/intelligence.trade.system/pull/219), включая требование Issue #205: долгоживущие Bybit realtime providers, REST recovery и generation fencing, достоверная обработка конкурентных transport callbacks, безопасные retry и актуализация settlement metadata без пересоздания провайдера. Добавлены регрессионные unit- и PostgreSQL integration-тесты. PR-4 завершён по реализации, а полный G-06 остаётся в работе до последующих PR и приёмки оставшихся критериев. |
| 2026-10-29 | 3.68 | Подготовлена реализация PR-4 задачи #202, включая требование #205: account-scoped realtime worker/supervisor с generation fencing и recovery, а также автоматическая актуализация instrument settlement metadata. Изменения ещё не слиты; G-06 остаётся незавершённым, последующие части этапа вне scope. |
| 2026-10-28 | 3.67 | Проверенная база обновлена до `develop` @ `118ea83`: #209 / PR #216 и #210 / PR #217 слиты и закрыты, наряду с #212 / PR #214 и #213 / PR #215. Для #211 подготовлен PR #218; до ручного merge исправление не считается вошедшим в `develop`. G-06 и PR-4 realtime worker остаются незавершёнными. |
| 2026-10-22 | 3.66 | Проверенная база обновлена до `develop` @ `3e87c0a` после merge PR #215: Issue #213 закрыт, последняя задача в `develop` — Issue #213 / PR #215. Issue #209 / PR #216 остаётся в работе; статус G-06 не изменён, realtime worker и PR-4 не реализованы. |
| 2026-10-22 | 3.65 | Issue #213 закрыт после merge PR #215: устранён риск ложного открытия позиции после утраты REST evidence. Статус G-06 не изменён; realtime worker и PR-4 остаются незавершёнными. |
| 2026-10-21 | 3.64 | PR #214 вошёл в `develop` и устранил scoped REST ordering defect Issue #212. Issue #213 направлен на защиту пустого слота после утраты full REST evidence и считается исправленным только после принятия и слияния соответствующего PR. Статус G-06 не изменён, realtime worker и PR-4 не реализованы. |
| 2026-10-20 | 3.63 | Подготовлено отдельное исправление Issue #212 в PR #214: durable direct-WS provenance stamp по `PositionId`/CAS version и консервативная REST confirmation при отсутствии доказательств порядка; добавлены PostgreSQL migration и regression tests. Результаты pre-merge review/CI и Human Merge Gate относятся к PR, статус G-06 не изменён. Риск #213, PR-4 realtime worker и публичные API/SignalR contracts вне scope. |
| 2026-10-12 | 3.61 | Перед слиянием PR #199 уточнены критерий G-05 и документация frontend: timeline показывает каждую историческую рекомендацию, не делая вывода о смене рекомендуемого действия; компонент доступен после успешной загрузки пользовательской позиции с её `settlementAsset`, но не зависит от загрузки рынка, свечей и текущей оценки. Продуктовый scope, API v1, BFF и следующий обязательный шаг G-06 не изменились. |
| 2026-10-12 | 3.60 | Issue #198 завершает G-05 (PR #199): страница позиции получила свёрнутый по умолчанию блок «История позиции» с событиями изменения позиции, оценки и рекомендации из `GET /api/v1/positions/{id}/timeline`. События показываются в порядке API с кратким итогом и раскрываемыми подробностями; изменение позиции подписано как наблюдённое изменение состояния, а не ордер или исполнение, отсутствующее предыдущее состояние обозначается явно, историческая оценка и рекомендация не помечаются истёкшими. Доступны фильтр типов (минимум один тип), «Показать ещё» по opaque cursor и ручное «Обновить»; первая страница запрашивается только при первом раскрытии, без polling, sync и переоценки, а поздние ответы прежнего фильтра, обновления или другой позиции не применяются. BFF получил явный `GET /bff/me/positions/{id}/timeline` с allowlist `pageSize`, `type`, `cursor` без generic proxy и собственной валидации. API v1, Domain, persistence и правила оценки не менялись. Следующий обязательный шаг — G-06. |
| 2026-10-12 | 3.59 | Issue #193 завершает G-04: Web получил страницу позиции `/app/positions/{id}`, доступную из списка позиций и по прямому URL, с возвратом к списку с теми же фильтрами. Страница показывает параметры позиции в её активе расчёта, свечной график TradingView Lightweight Charts (`15m/1h/4h/1d`, начальный `1h`, до 200 свечей) с уровнями Entry, BreakEven, SL, TP, Liquidation и ближайшими support/resistance, рыночный контекст, последнюю оценку и рекомендацию с причинами, временной валидностью и условиями пересмотра. Переоценка выполняется только по явной команде «Переоценить» (CSRF, без sync подключения); `409 position_not_evaluable` отображается по machine-readable `reason`. UI отличает истёкшую оценку и более свежий market context от снимка оценки, не подменяет отсутствие рекомендации действием «Удерживать», изолирует сбои областей и поздние ответы другой позиции или интервала. BFF получил явные `GET /bff/me/positions/{id}`, `/market`, `/candles` (allowlist `interval`, `limit`), `/evaluation` и `POST /bff/me/positions/{id}/evaluation` без generic proxy; client позиций не выполняет automatic retry, кроме единственного повтора после `401` + refresh. API v1, Domain и правила оценки не менялись. Следующий обязательный шаг — G-05. |
| 2026-10-12 | 3.58 | Issue #194 расширил этап G до основного Web-клиента и realtime-контура фактического состояния: добавлен новый G-06 «Реализовать realtime-наблюдение фактического состояния Bybit и reconciliation», browser SignalR integration перенесён в G-07 с критерием полного потока до обновления Web без F5 и ручной синхронизации, адаптивность/доступность и дизайн-система/обработка ошибок перенумерованы в G-08 и G-09. Этап H сужен до непрерывного интеллектуального сопровождения H-01 — H-06: он больше не отвечает за получение фактических изменений с биржи, H-02 уточнён до триггеров, частоты и условий повторной оценки, а дублирующая D-06/F-07 задача публикации событий жизненного цикла позиции удалена. Граница первого MVP требует автоматического обновления фактического состояния при исправном наблюдении и явной degraded/stale semantics при потере актуальности. Принят ADR-0006; runtime, API, SignalR, schema и dependencies не изменялись. Следующий обязательный шаг — G-04. |
| 2026-10-08 | 3.57 | Финально синхронизирована документация G-03 перед merge: фактически реализованный React/BFF и `/app` больше не перечислены как отсутствующие, legacy market-analysis boundary перенесён из «заготовки» в реализованные compatibility-возможности, а `docs/product/capability-map.md` уточняет доступную account-scoped сводку и оставшийся scope G-04 — G-06. |
| 2026-10-08 | 3.56 | По второму Approved Plan Amendment Issue #189 удалён legacy `PortfolioSnapshotAssembler`: после G-03 стоимость и PnL `OpenPosition` выражены в `SettlementAsset` и не могут без currency conversion проецироваться в `PositionValueUsd` / `UnrealizedPnlUsd`. `PortfolioSnapshot` и `OpenPositionSnapshot` сохранены как legacy wire types, `POST /api/market-analysis/snapshot` по-прежнему возвращает `PortfolioSnapshot.Unavailable`; `llm-payload` 1.0 и `/api/v1/*` не изменялись, currency conversion не вводилась. |
| 2026-10-07 | 3.55 | Issue #189 завершает G-03: главная страница Web показывает обзор выбранного подключения — account-level капитал, доступные средства и нереализованный PnL в USD, количество текущих позиций, экспозицию по каждому активу расчёта без суммирования и конвертации разных активов, свежесть (оценивается на момент ответа), полноту и состояние синхронизации; доступна ручная синхронизация без автоматических повторов; списки текущих и закрытых позиций поддерживают фильтры состояния, направления и exact symbol и cursor pagination. В Domain добавлен exchange-neutral `SettlementAsset` позиции (Bybit `settleCoin`), account-level PnL отделён от суммы position-level PnL; migration `AddPositionSettlementAssetAndAccountUnrealizedPnl` выполняет backfill Linear USDT/USDC по суффиксу symbol и fail-fast останавливается на строках, актив которых нельзя определить достоверно. API v1 аддитивно получил `settlementAsset`, `currentPositionCount` и `exposures[]`; BFF — явные `GET /bff/me/exchange-accounts/{id}/portfolio`, `POST /bff/me/exchange-accounts/{id}/sync` (CSRF) и `GET /bff/me/positions` с query allowlist, без generic proxy. Требование «критические позиции» исключено из G-03: risk classification, evaluation и recommendation остаются последующим этапам. Следующий обязательный шаг — G-04. |
| 2026-10-07 | 3.54 | Issue #187 принял ADR-0005 по расширяемой внешней аутентификации: provider-specific вход остаётся внутри Identity, external login сопоставляется через `LoginProvider + ProviderKey` с единым `ApplicationUser.Id`, который сохраняется как OpenIddict `sub` и Domain `UserId`; email не используется для автоматического объединения identity. В ROADMAP добавлены параллельные G-AUTH-01 — G-AUTH-03 для базовой external authentication, административного управления провайдерами и ЕСИА. G-AUTH не является prerequisite для G-03 — G-08, следующим обязательным шагом остаётся G-03; production code и runtime contracts не изменялись. |
| 2026-10-06 | 3.53 | Issue #184 завершает G-02: в Web появилась страница «Подключения» для управления read-only подключениями Bybit — список, включая отключённые, добавление, переименование, проверка, замена ключей, отключение с подтверждением и восстановление; после каждой mutation список перечитывается через REST. Подключение получило обязательное пользовательское `displayName` (trim, до 100 символов, сохраняется при disconnect/reconnect; migration `AddExchangeAccountDisplayName` с backfill существующих строк). По pre-release policy v1, зафиксированной в `docs/api-v1-conventions.md`, management API перенесён на `/api/v1/me/exchange-accounts` без compatibility alias, добавлен `PATCH` rename (`renameExchangeAccount`), список включает отключённые подключения; sync и portfolio остаются под `/api/v1/exchange-accounts/{id}`. BFF получил явные `/bff/me/exchange-accounts/**` endpoints без generic proxy, с CSRF, `no-store`, сохранением `ProblemDetails` и единственным повтором после `401` + refresh. Provider identity не публикуется, credentials не попадают в логи, ответы и browser storage. Следующий обязательный шаг — G-03. |
| 2026-10-06 | 3.52 | Issue #182 выполнил prerequisite G-02: в области пользователя `UserId + ExchangeId + ProviderIdentity` соответствует не более чем одному `ExchangeAccountId`, что гарантирует нефильтрованный PostgreSQL unique index (migration `EnforceUniqueExchangeAccountProviderIdentity` без cleanup/backfill). `POST /api/v1/exchange-accounts` возвращает `201 Created` для нового provider-side аккаунта, `200 OK` при восстановлении `Disabled`-подключения с прежним `ExchangeAccountId`, историей и новыми проверенными credentials и `409 exchange_account_already_exists` для активного duplicate; failed verification не изменяет `Disabled`-подключение, конкурентные connect/reconnect завершаются controlled conflict без partial state. Master account и subaccounts Bybit остаются отдельными подключениями, provider identity не публикуется, rotation/verify semantics не изменены. Lifecycle и concurrency покрыты Domain/Application/API и PostgreSQL integration tests. G-02 не начат и остаётся следующим обязательным шагом. |
| 2026-10-05 | 3.51 | По Human Decision G-01 отмечен завершённым перед merge PR #181: создан самостоятельный React-клиент и отдельный ASP.NET Core BFF за единым browser-facing origin, реализованы OAuth/OIDC login, server-side browser session, CSRF-защищённый logout, full SSO logout, безопасный refresh lifecycle, базовая адаптивная оболочка, независимые Docker/CI paths и синхронизированная документация. Review findings устранены и inline threads закрыты; после documentation commit требуется новый exact-head CI/Re-review перед merge. Следующий обязательный шаг — G-02. |
| 2026-10-02 | 3.50 | По Human Decision Tech-G13 отмечен завершённым перед ручным merge PR #179: migrations и EF Core design-time tooling получили явный environment-only configuration contract с fail-fast/secret-safe validation без connectivity gate; `Authentication.TestSeeder` закреплён как one-shot исключение поверх стандартного `IConfiguration`; startup-only lifecycle и документация синхронизированы. External Review и live Human Merge Gate check не выявили blocker findings, exact-head CI текущего implementation head был зелёным; после documentation commit требуется новый exact-head Re-review перед merge. Следующий обязательный шаг — G-01. |
| 2026-10-01 | 3.48 | По Human Decision Tech-G11 отмечен завершённым перед ручным merge PR #175: `SnapshotFreshness` переведён на стандартный Options pipeline с `ValidateOnStart`, удалён production fallback `SnapshotFreshnessOptions.Default`, добавлена строгая startup validation и regression coverage operational runtime options. External Review и live Re-review не выявили blocker findings, exact-head CI был зелёным; публичные API contracts и runtime semantics валидной конфигурации сохранены. Следующий обязательный шаг — Tech-G12. |
| 2026-10-01 | 3.47 | Issue #172 добавил перед G-01 три последовательные задачи по унификации конфигурации: Tech-G11 для runtime Options и startup validation, Tech-G12 для fail-fast проверки критичной infrastructure/security configuration, Tech-G13 для migrations/design-time tooling и startup-only lifecycle. Tech-G01 — Tech-G10 остаются завершёнными; следующий обязательный шаг — Tech-G11. Production/runtime code, публичные API contracts, OpenClaw и CI в этой задаче не изменялись. |
| 2026-09-30 | 3.46 | Issue #164 завершает Tech-G10: response mapping и сложный query parsing вынесены из API controllers, v1 enum mappings стали explicit, account-scoped portfolio переведён в отдельный controller. Characterization, API/OpenAPI и architecture tests подтвердили сохранение HTTP/wire/security contracts; Tech-G10 отмечен завершённым по Human Decision после успешных pre-merge checks, следующим шагом назначен G-01. |
| 2026-09-30 | 3.45 | Issue #167 добавил Tech-G10 перед G-01 как отдельный behavior-preserving refactoring API-контроллеров и синхронизировал ближайшую очередь разработки с Issue #164. Tech-G09 остаётся завершённым, Tech-G10 становится следующим обязательным шагом; production code, API contracts, agent workflow и runtime в этой задаче не изменялись. |
| 2026-09-29 | 3.44 | Усилена проверка machine-readable PR metadata: основная ссылка на Issue, Approved Plan и Amendments отделены от примеров в HTML comments и fenced code, PR template синхронизирован со строгим форматом, а активная документация больше не хранит быстро устаревающий reviewed-state fingerprint. |
| 2026-09-29 | 3.43 | Tech-G09 финализирован после исправления последнего review finding по совместимости PR template с validator: exact-head CI зелёный, final live External Re-review не выявил valid blockers, review threads закрыты. Статус Tech-G09 — ✅; следующим шагом назначен G-01 — React-панель и BFF. |
| 2026-09-28 | 3.42 | По явному Human Decision опубликован третий Approved Plan Amendment: Tech-G09 разрешено зафиксировать как ✅ после успешных pre-merge проверок до ручного merge PR #166. Implementation cleanup завершён, exact-head CI зелёный, final live External Re-review пройден, valid blockers отсутствуют и review threads закрыты; отдельный Human Merge Gate и ручной merge по-прежнему обязательны. |
| 2026-09-28 | 3.41 | Final live External Re-review PR #166 завершён: cleanup второго Approved Amendment проверен, exact-head CI зелёный, valid blocker findings отсутствуют, review threads закрыты. Tech-G09 остаётся в работе до Human Merge Gate и merge PR #166. |
| 2026-09-27 | 3.40 | По Human Decision и второму Approved Plan Amendment Tech-G09 упрощён: strict real-time plan-freshness, trusted event workflow и Integrity Incident automation выведены из scope; authoritative freshness boundary перенесён на live External Re-review + Human Merge Gate. Tech-G09 остаётся в работе до cleanup, exact-head CI, final live External Re-review, отсутствия valid blockers, Human Merge Gate и merge PR #166; backend runtime, OpenClaw и Tech-G10 не изменялись. |
| 2026-09-27 | 3.39 | Issue #165 продолжает Tech-G09: candidate PR validation, доверенная связь PR → Issue/Approved Plan и regression-tested structural validators подготовлены. Trusted workflow ожидает публикации через отдельный bootstrap PR в `main`; required `plan-freshness` и end-to-end event verification остаются обязательными до завершения Tech-G09 и начала G-01. Backend runtime и OpenClaw не изменялись. |
| 2026-09-27 | 3.38 | Issue #162 завершает Tech-G08: root `AGENTS.md` стал control plane, workflow разделены на project-owned Discovery/Delivery/PR Review skills, Infrastructure и Identity получили локальные instructions, а каталог skills отделяет project-owned от external. Tech-G09 остаётся следующим обязательным шагом перед G-01; validator, durable Plan mechanism, CI и templates не изменялись. |
| 2026-09-27 | 3.37 | Issue #160 добавил Tech-G08 и Tech-G09 перед G-01 и уточнил критерий G-01 о синхронизации frontend agent instructions с фактически принятой архитектурой. Последовательность agent-first подготовки отражена в ROADMAP и README; этап G остаётся текущим. AI-инструкции, skills, templates, CI и runtime в этой задаче не изменялись. |
| 2026-09-26 | 3.36 | Issue #158 завершает Tech-G07 перед G-01: generic framework/programming exceptions больше не превращаются в validation failures и сохраняют `500 internal_error` diagnostics; явные `/api/v1` auth failures получили стабильные ProblemDetails и Bearer challenge semantics; `position_not_evaluable` публикует явную machine-readable reason; OpenAPI, API contract documentation и README синхронизированы. Этап F и SignalR auth contract не изменялись. |
| 2026-09-26 | 3.35 | Issue #156 синхронизировал ROADMAP с аудитом обработки ошибок и эксплуатационной наблюдаемости: этап F сохранён завершённым, перед G-01 добавлен Tech-G07 для нормализации error contract, в H добавлена отдельная terminal failure/poison-event semantics для application events, а L-01/L-02/L-03/L-04/L-07 получили измеримые требования к structured logging, telemetry, health/degraded semantics, resilience и operational alerts. Runtime и contract documentation в этой задаче не изменены. |
| 2026-09-25 | 3.34 | Issue #152 завершает Tech-G06: API composition root разделён по concerns с явным HTTP pipeline в `Program.cs`, добавлены regression-проверка shared realtime singleton и Compose smoke для повторного seeding/password mismatch; `Authentication.TestSeeder` нормализован без изменения OAuth/OIDC semantics, `Api/AGENTS.md` синхронизирован. Следующим функциональным шагом остаётся G-01 — основной React-клиент. |
| 2026-09-23 | 3.28 | Issue #142 завершает Tech-G01 перед этапом G: исправлен coverage quality gate для hand-written production code с диагностикой по assemblies, добавлены regression tests tooling и расширены contract tests публичного Bybit adapter без изменения runtime-поведения. |
| 2026-09-22 | 3.26 | Issue #138 сформировал отдельный продуктовый слой документации: Product Vision, Capability Map, Product Concepts и Product Scenarios отделены от текущего ROADMAP. Документ одновременно синхронизирован с уже merged Issue #136 / PR #137: F-07 отмечен завершённым, user-scoped SignalR `/hubs/v1/updates` и включённый outbox dispatcher отражены в текущем состоянии, следующим шагом назначен F-08. Долгосрочные Journal, Screener, AI, Social/Copy Trading и GinArea-направления зафиксированы без изменения порядка этапов F–N. |
| 2026-09-21 | 3.25 | Issue #134 завершает F-06: добавлен user-scoped `GET /api/v1/positions/{id}/timeline`, объединяющий persisted position changes, assessments/evaluations и recommendations с bounded PostgreSQL projections, deterministic newest-first ordering, versioned opaque cursor и repeatable type filter. Domain не изменялся; по PostgreSQL query-plan evidence через EF Core migration добавлены chronology indexes `ix_position_changes_position_occurred_at_sequence` и `ix_recommendations_position_created_at_id`; F-07 остаётся следующим шагом. |
| 2026-09-21 | 3.24 | Issue #128 завершает F-05: добавлены user-scoped GET/POST evaluation, latest assessment query, evaluation-time portfolio freshness, typed configuration с risk limits `20/200/50`, explicit v1 read model и stable `position_not_evaluable` error. Следующий шаг — F-06: timeline позиции. |
| 2026-09-21 | 3.23 | Issue #126 завершает F-04: добавлены user-scoped position market identity projection, `/api/v1/positions/{id}/market` через существующий cached public snapshot pipeline и `/api/v1/positions/{id}/candles` с bounded interval/limit contract, explicit v1 DTO mapping, OpenAPI synchronization и API/Application/PostgreSQL/architecture coverage. Следующий шаг — F-05: единый evaluation workflow и read model. |
| 2026-09-20 | 3.22 | Issue #124 / PR #125 завершает F-03: добавлены user-scoped read endpoints позиций и account-scoped portfolio, SQL-side filtering/seek pagination без загрузки `PositionChanges`, versioned opaque cursor, explicit v1 DTO/enums, metadata-driven OpenAPI authorization и API/PostgreSQL contract coverage. Следующий шаг — F-04: position-scoped market context и свечи. |
| 2026-09-20 | 3.21 | PR #117 завершил F-02: канонический `/api/v1/exchange-accounts` покрывает list/connect/verify/credential rotation/sync/disconnect, pre-v1 routes удалены, user scope и стабильные ProblemDetails/OpenAPI contracts проверены тестами. Для exchange account введена обязательная provider-side identity (Bybit `userID`): один `ExchangeAccountId` сохраняет один внешний аккаунт на всём lifecycle, rotation другого account/subaccount отклоняется без mutation, persistence/CAS запрещает rebinding. Добавлена migration `provider_account_id NOT NULL`, PostgreSQL race/rollback/invariant coverage и корректное различение permission-denied при чтении positions. Следующий шаг — F-03: read API позиций и account-scoped portfolio. |
| 2026-09-18 | 3.20 | PR #112 завершил F-01: зафиксированы canonical `/api/v1` contracts, typed DTO/read models, route-scoped JSON conventions с единым поведением для JSON media types, стабильный ProblemDetails и cursor pagination foundation; добавлены HTTP/API contract tests и v1-scoped OpenAPI enum synchronization. Pre-v1 `api/exchange-accounts` сохранён без v1 alias, public market-analysis boundary не изменена. Следующим шагом остаётся F-02 — lifecycle подключений к биржевым аккаунтам. |
| 2026-09-16 | 3.19 | По review PR #110 устранены замечания Codex/Copilot: SignalR wire contract уточнён как отдельный от OpenAPI и требует serialization/approval tests для client-facing event names и payload schemas; в Stage M разделены cross-account read model и расширенная portfolio analytics без дублирования; ADR-0002 синхронизируется с актуальными примерами `/api/v1` и этапами F. |
| 2026-09-16 | 3.18 | По review Issue #109 уточнены границы Stage F/G/H: SignalR browser integration закреплена за BFF без выдачи access token в JavaScript; в состав F-01 включено решение по миграции существующего pre-v1 `api/exchange-accounts`; для списка позиций зафиксированы pagination/default active states и фильтры; `evaluation` получил обязательные temporal/input identity metadata и nullable recommendation; G-05 больше не зависит от market-monitoring events до H-04; публичный market-analysis API отделён от legacy `snapshot`; OpenAPI/API contract tests должны сопровождать каждый PR F-02 — F-07, а F-08 выполняет финальную проверку полноты. |
| 2026-09-16 | 3.17 | Issue #109: перед реализацией этапа F пересмотрен пользовательский API. API больше не копирует доменные агрегаты один в один: введён единый position `evaluation` для assessment + current recommendation, account-scoped portfolio, position-scoped market/candles и единый timeline. `sync` отделён от evaluation; добавлены verify и безопасная ротация credentials; удалены из плана неоднозначный `refresh`, отдельный `/portfolio/risk`, общий `/portfolio` без доменной модели и преждевременные acknowledge/dismiss commands. SignalR зафиксирован как user-scoped invalidation channel с восстановлением через REST. Этап F разбит на F-01 — F-08 и отдельные ближайшие PR; acknowledge/dismiss перенесены в I, cross-account portfolio — в M. |
| 2026-09-16 | 3.16 | PR #102 merged в `develop` и завершил E-08.2: применение `RecommendationStabilityPolicy`, persisted baseline-bound pending state, CAS/retry, user isolation и атомарную публикацию/замену recommendation. Stage E отмечен завершённым; correlation model перенесена в Stage M и больше не блокирует E-10. PR #105 завершил техническую стабилизацию перед F: обязательные DI dependencies, conditional persistence registration, `global.json`, CI push checks, aggregate coverage gate и NuGet vulnerability check. Уточнены семантика статуса «Завершено», граница E/F/H и правило синхронизации применимых `AGENTS.md` с изменениями архитектуры/tooling. Текущий этап — F. |
| 2026-09-15 | 3.15 | PR #100 merged в `develop`; E-08.2 реализует применение `RecommendationStabilityPolicy`, persisted baseline-bound pending state, CAS, user isolation, partial unique current index и транзакционную публикацию successor. До merge PR #102 E-08 оставался 🟡; следующим этапом становился F. |
| 2026-09-14 | 3.14 | В PR #100 к Issue #99 исправляются review findings E-08.1: candidate/pending temporal validation и replay idempotency, risk-safe policy/priority ordering, mixed capacity semantics, inherited portfolio reasons и strict JSON regression coverage. PR ещё не merged; следующим остаётся E-08.2. |
| 2026-09-14 | 3.13 | PR #98 merged в `develop`; E-07 отмечен завершённым. В E-08.1 добавлена чистая доменная anti-chatter/stability policy с semantic comparison, typed decisions/reasons, cooldown, hysteresis, safety bypass и strict stability profile в policy hash. Persistence и orchestration замещения остаются E-08.2. |
| 2026-09-13 | 3.12 | PR #96 merged в `develop`; E-07 реализован в PR #98 к Issue #97: добавлены typed continuation conditions/evaluator, safety-safe Watch fallback, policy identity/expiry invalidation, strict persistence JSON, PostgreSQL migration и precision-safe lifecycle round-trip. Следующим остаётся E-08; PR #98 ещё не merged. |
| 2026-09-13 | 3.11 | Закрыты финальные safety замечания PR #96: trusted evaluation и persistence rehydration больше не являются публичными creation paths, degraded compatibility creation ограничен `Watch + DoNotAdd`, отсутствие policy path стало fail-fast; E-07/E-08 не начаты. |
| 2026-09-12 | 3.10 | В PR #96 исправлены review issues E.2: NonProtective stop, legacy creation bypass, preservation of compatibility reasons, truthful Watch/liquidation reasons, portfolio-safe headroom reasons, gross-exposure concentration sizing, semantic jsonb immutability comparison и runtime/API/Docker policy wiring; E-07/E-08 не начаты. |
| 2026-09-11 | 3.9 | Реализован PR E.2 (Issue #95): добавлены строгий внешний JSON `PolicyDefinition` с canonical SHA-256 identity, чистая детерминированная `RecommendationPolicy`, все семь `PositionAction`, структурированные confidence/priority/action reasons, независимый `AddDecisionResult` с hard guards и консервативным maximum additional size, policy identity binding, immutable decision persistence и безопасное legacy-восстановление; E-07 и E-08 не начаты, E-10 остаётся частичным. |
| 2026-09-11 | 3.8 | Уточнён статус PR E.1: добавлены level/current-price и data-quality regression cases, исправлена trailing-stop semantics, расширена configuration identity и structured persistence coverage; E-09 остаётся частичным до enforcement recommendation actions, E-10 — до появления correlation-модели. |
| 2026-09-11 | 3.7 | Реализован PR E.1: единый воспроизводимый вход и `PositionAssessmentService`, структурированные детерминированные признаки позиции, неотключаемый запрет повышения риска при stale/partial/uncertain данных, long/short и граничные сценарии; E-04 — E-08 оставлены для следующего PR. |
| 2026-09-11 | 3.6 | Перед этапом E зафиксировано направление к внешне конфигурируемой политике рекомендаций: параметры политики загружаются через валидируемый `PolicyDefinition`, каждая версия идентифицируется version/hash для воспроизводимости, критические safety-инварианты остаются в C#, а архитектура должна позволять последующий переход к декларативным правилам и Rule Engine без обязательной реализации собственного DSL в Stage E. |
| 2026-09-10 | 3.5 | Выполнена техническая подготовка перед этапом E в Issue #90 / PR #91: нормализованы инструкции для coding agents, OpenClaw изолирован до этапа K, набор project-scoped Agent Skills приведён к общей для Codex и Copilot структуре, XML-документация C# переведена на русский язык и ROADMAP синхронизирован с завершённым Stage D. Следующим остаётся E-01. |
| 2026-09-10 | 3.4 | Реализован D-07 (Issue #88, PR #89): добавлен process-local HybridCache для финального публичного `MarketSnapshot` с TTL 1 секунда, per-key single-flight, independently owned DI scope для source build, cancellation-safe ожиданием, fail-fast options validation и telemetry; Stage D завершён, следующим выбран E-01. |
| 2026-09-09 | 3.3 | Исправлены замечания D-06 в PR #87: no-op sync не создаёт lifecycle event, position events несут PositionChangeSequence и temporal metadata, dispatcher сериализует одну позицию внутри batch, default Enabled=false, bounded claim identity и добавлены dispatcher pipeline tests; D-07 остаётся следующим этапом. |
| 2026-09-09 | 3.2 | Реализован D-06 (Issue #86): добавлены versioned position/sync-degraded events, PostgreSQL transactional outbox в общей sync-транзакции, at-least-once API dispatcher с lease/retry и explicit EventId idempotency contract; следующим выбран D-07. |
| 2026-09-09 | 3.1 | Реализован D-05: добавлены system-scoped keyset-кандидаты Connected/Unavailable, bounded background sweep со scope на аккаунт, TimeProvider-расписание без overlap/catch-up storm, scheduler lag, LastSyncedAt telemetry и PostgreSQL candidate tests; следующая задача — D-06. |
| 2026-09-09 | 3.0 | Реализован D-04: добавлен persisted account observation watermark, bounded CAS retry без повторного Bybit IO, безопасные AlreadyApplied/Superseded outcomes, защита от старых position observations и PostgreSQL race tests; следующим выбран D-05. |
| 2026-09-08 | 2.9 | Реализован D-03: degraded balance/positions observations сохраняют правдивый PortfolioState, переводят неподтверждённые позиции в Unknown/Stale, не сдвигают LastSyncedAt и восстанавливаются следующим полным наблюдением; следующий этап — D-04. |
| 2026-09-08 | 2.8 | Реализован D-02: добавлены единый application-сценарий ручной синхронизации Bybit Unified/Linear, account-scoped reconciliation с CAS, сохранение PortfolioState и атомарная persistence phase; следующий этап — D-03. |
| 2026-09-08 | 2.7 | По результатам проверки `develop` на коммите `74a91f4` этап C и C-08 отмечены завершёнными: PostgreSQL integration suites покрыли migrations, persistence, concurrency, user isolation, OAuth/OIDC и credential security. Документация синхронизирована с кодовой базой, следующим этапом назначен D-01. |
| 2026-09-08 | 2.6 | В PR #73 завершён Tech-03: добавлены структурированное логирование, прикладная телеметрия и контролируемая устойчивость внешних вызовов. Техническая подготовка перед этапом D завершена. |
| 2026-09-08 | 2.5 | В PR #71 завершён Tech-02: добавлены единый `ProblemDetails` contract, центральный `IExceptionHandler` и безопасное mapping exception → HTTP. |
| 2026-09-07 | 2.4 | Выполнена техническая подготовка перед этапом D: приватный exchange boundary получил явный результат баланса, нейтральную классификацию failures, сохранённую cancellation-семантику и coverage artifact. D-01 по-прежнему не начат; HTTP error handling и resilience остаются отдельными задачами. |
| 2026-09-07 | 2.3 | В Issue #66 и PR #67 реализована защита Bybit credentials: AES-256-GCM payload с AAD user/account identity, внешний key ring, CAS rotate/revoke/reprotect, PostgreSQL security tests и безопасная Compose/CI/Aspire конфигурация. Следующий этап — D-01; C-08 остаётся частично выполненным. |
| 2026-09-07 | 2.2 | В Issue #64 и PR #65 реализован C-06: user-delegated `sub` сопоставляется с Domain `UserId`, user-owned repository operations получают явный scope, foreign identifiers не раскрывают данные и не изменяют CAS/history, а PostgreSQL и Bearer E2E tests подтверждают изоляцию. Следующая задача — C-07. |
| 2026-09-07 | 2.1 | В PR #63 завершено исправление C-05A: добавлены explicit Identity migration runner и Compose/Aspire ordering, lockout policy/tests, public issuer и internal metadata separation, overlapping signing certificates/JWKS rollover, explicit short access-token lifetime, runtime auth smoke и обновлены migration/Docker/CI instructions. Следующим этапом остаётся C-06. |
| 2026-09-07 | 2.0 | Реализован C-05A: отдельный Identity host на ASP.NET Core Identity + OpenIddict, отдельная PostgreSQL persistence и migration stream, Authorization Code + PKCE (S256), signed JWT access tokens, discovery/JWKS, независимая JwtBearer validation в Api и PostgreSQL integration proof. Следующим этапом остаётся C-06. |
| 2026-09-05 | 1.9 | ADR-0003: ASP.NET Core Identity + OpenIddict выбран как self-hosted Authorization Server; Identity boundary отделена от resource server; Identity/OpenIddict persistence отделена от business persistence; C-05A больше не выбирает provider, а реализует принятое решение. Обновлены README, AGENTS и ближайшая очередь runtime PR; решение зафиксировано в PR #61. |
| 2026-09-05 | 1.8 | ADR-0001 сохранён как историческое решение и помечен Superseded; принят ADR-0002 по client-agnostic authentication contract: OAuth 2.0/OpenID Connect, Bearer access tokens и signed JWT для защищённого API. Зафиксированы границы Authorization Server и Resource Server, user-delegated `sub` → Domain `UserId`; machine/service principals отделены от Domain users, React → BFF → API, Authorization Code + PKCE для public clients, Device Authorization/PKCE для CLI, Client Credentials для будущих machine clients, anonymous public market endpoints и отдельная ответственность C-06 за authorization/isolation. C-05A переработан под выбор Authorization Server и JWT Bearer foundation; BFF закреплён за G-01. |
| 2026-09-04 | 1.7 | Принят ADR-0001 по аутентификации пользователей (C-05): для первого Web MVP выбраны ASP.NET Core Identity и secure HttpOnly cookie, с единым authenticated principal для REST и будущего browser SignalR; зафиксированы CSRF, cookie security, стабильный `UserId`, публичные и приватные endpoints, а также отложенные native/OIDC-сценарии. Runtime authentication выделена в отдельный следующий шаг C-05A; C-06 остаётся отдельным этапом UserId isolation. |
| 2026-09-04 | 1.6 | Реализована оптимистическая конкурентность (C-04): persistence-neutral ConcurrencyVersion/Versioned<T> и ConcurrencyConflictException в Application; GetByIdAsync/SaveAsync репозиториев ExchangeAccount, Position и Recommendation переведены на compare-and-swap по версии (без retry); добавлена миграция AddConcurrencyVersion с безопасным backfill существующих строк; добавлены детерминированные PostgreSQL-тесты на конфликт версий, откат истории позиции при устаревшей записи, dynamic-only обновления, последовательные версии, blind overwrite и удалённую строку. C-04 завершён; auth, user isolation и security остаются в следующих PR. |
| 2026-09-04 | 1.5 | В PR #52 исправлены восстановление dynamic-only состояния позиции, канонизация PostgreSQL timestamps и валидация inherited reasons для Assessment/Recommendation. C-02 и C-03 остаются завершёнными, C-08 выполнен частично; concurrency, auth, user isolation и security остаются в следующих PR. |
| 2026-09-04 | 1.4 | Добавлено постоянное relational-хранение доменного состояния: migrations, repository ports, persistence entities, explicit rehydration и PostgreSQL Testcontainers round-trip tests. C-02 и C-03 завершены, C-08 выполнен частично; concurrency, auth и user isolation остаются в следующих PR. |
| 2026-09-04 | 1.3 | Учтены PR #38, #40, #42, #44 и #46. Этап B завершён: добавлены типизированные идентификаторы, домены аккаунта и позиции, жизненный цикл и история позиции, состояние и риск портфеля, оценки и рекомендации. Текущим этапом назначен C — хранение, безопасность и пользователи. |
| 2026-09-02 | 1.2 | Учтены PR #34 и завершение разделения биржевого слоя Bybit; задачи A-05 — A-07 отмечены завершёнными. Сквозная проверка прежней OpenClaw-цепочки удалена из этапа A. BTC Daily Check зафиксирован как изолированный публичный сценарий, а переосмысление роли OpenClaw, контракты и сквозные тесты агентного контура перенесены на этап K после проверки первого MVP. |
| 2026-09-01 | 1.1 | Проанализирован `ROADMAP.md` из `task/31-add_roadmap`. Добавлены непрерывное наблюдение, проверка качества рекомендаций, расширенный ИИ-анализ, продуктовые детали React и уведомлений. Действие по позиции отделено от решения об увеличении риска. Текущим этапом назначен домен аккаунта и позиции. |
| 2026-09-01 | 1.0 | Создана актуальная дорожная карта. Учтён PR #28 и состояние `develop` на коммите `5bf3a7a`. |
