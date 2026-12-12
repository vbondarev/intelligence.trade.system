# Инструкции GitHub Copilot

Для постоянных repository rules используй корневой `AGENTS.md`. Дополняй его применимыми локальными `AGENTS.md` и path-specific instructions из `.github/instructions/`.

Для C# дополнительно применяй `backend/src/AGENTS.md`. Актуальное состояние и последовательность этапов определяй по `ROADMAP.md`, а требования конкретной задачи — по связанному GitHub Issue и Approved Implementation Plan.

Для выполнения одной задачи или списка по порядку используй `.agents/skills/dev-flow/SKILL.md` в пределах поручения владельца.

Выбирай project-owned workflow skill по стадии:

- до согласованного Issue — `.agents/skills/dev-discovery/SKILL.md`;
- после Issue до PR sanity check — `.agents/skills/dev-delivery/SKILL.md`;
- для External Review — `.agents/skills/dev-pr-review/SKILL.md`.

Следуй явно указанной иерархии instructions и routing; не предполагай скрытого vendor-specific precedence между инструкциями и skills.
