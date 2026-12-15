# Настройки проекта

## Ветки

Целевая ветка — `develop`.

## Метки

Назначай ровно один `type:*` и один или несколько фактически применимых `area:*`:

- `type:feature` — новая функциональность;
- `type:bug` — исправление некорректного поведения;
- `type:refactor` — внутренняя структура без намеренного изменения поведения;
- `type:documentation` — документация и repository instructions;
- `type:maintenance` — CI, tooling и техническое обслуживание.

Доступные области: `area:domain`, `area:application`, `area:api`, `area:market-intelligence`, `area:infrastructure`, `area:exchange`, `area:identity`, `area:frontend`, `area:platform`, `area:ci`, `area:agent-workflow`, `area:openclaw`. Не назначай область только потому, что задача использует существующую возможность этого слоя.

Добавляй labels `impact:breaking-change`, `impact:performance`, `risk:security` и `follow-up` только при соответствующем смысле. Labels классифицируют Issue и не являются workflow state; Pull Request наследует актуальные labels связанного Issue.

## CI

Сверяй обязательный ci-gate, область Build and Test и фактическую пару по [правилам ревью](../../.agents/skills/dev-pr-review/SKILL.md).

## Доступ

Назначай vbondarev на создаваемые Issue и PR, проверяй назначение. Сверяй полномочия и доверенное авторство по [корневым инструкциям](../../AGENTS.md).

## Местные инструкции

[Условия завершения задачи](https://github.com/vbondarev/intelligence.trade.system/blob/develop/docs/development/README.md#условия-завершения-задачи) · [Поставка](README.md#проверка-поставки-после-слияния) · [Корневые инструкции](../../AGENTS.md) · [Дорожная карта](../../ROADMAP.md)

Для [подготовки Issue](prompts/%D0%9F%D1%80%D0%BE%D0%BC%D1%82%20%E2%84%963%20%E2%80%94%20GitHub%20Issue%20=%20WHAT.md) и [публикации](prompts/%D0%9F%D1%80%D0%BE%D0%BC%D1%82%20%E2%84%963.1%20-%20%D0%9F%D1%83%D0%B1%D0%BB%D0%B8%D0%BA%D0%B0%D1%86%D0%B8%D1%8F%20Issue.md) используй местные карточки. Источники условий завершения для новых задач перечислены ниже. Для прежних сохрани утверждённый текст.

- Основание, N/A, авторство, неизменяемость комментариев, поправки и STOP — [Delivery](../../.agents/skills/dev-delivery/SKILL.md) и [согласование](README.md#согласование-плана-и-возобновление-работы).
- Реализация в границах, тесты либо причины неприменимости, полная и финальная самопроверки, документация, ссылки в commit и Draft PR, проверка PR — [№6](prompts/%D0%9F%D1%80%D0%BE%D0%BC%D1%82%20%E2%84%966%20%E2%80%94%20Coding-agent%20Implementation.md) и [шаблон PR](../../.github/pull_request_template.md).
- Независимая проверка актуальной версии, разбор замечаний, перепроверка и допуск по №8, №10 или №12 §4B, актуальные HEAD, BASE и CI — [проверка PR](../../.agents/skills/dev-pr-review/SKILL.md) и [№12](README.md#порядок-выполнения-12).
- Решение до слияния — [№13](README.md#решение-о-слиянии). После слияния примени правило поставки выше.

## Описание PR

В [шаблоне PR](../../.github/pull_request_template.md) первая строка — `Closes #`. Допиши номер Issue без пробела после решётки. Проверь [основание реализации](../../.github/scripts/check-pr-approved-plan.py), включая авторство, неизменность и порядок поправок. Сохрани [карточку ожидаемого результата №11](prompts/%D0%9F%D1%80%D0%BE%D0%BC%D1%82%20%E2%84%9611%20%E2%80%94%20Pre-Merge%20Documentation%20&%20Completion.md) и [проверки поставки №14](prompts/%D0%9F%D1%80%D0%BE%D0%BC%D1%82%20%E2%84%9614%20%E2%80%94%20Post-Merge%20Verification.md).
