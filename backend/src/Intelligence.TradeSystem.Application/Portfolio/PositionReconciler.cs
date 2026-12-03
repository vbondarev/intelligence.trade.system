using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.History;
using Intelligence.TradeSystem.Domain.Identity;

namespace Intelligence.TradeSystem.Application.Portfolio;

/// <summary>
/// Сопоставляет <see cref="OpenPositionsObservation"/> с текущим набором бизнес-позиций
/// (<see cref="Position"/>) одного биржевого аккаунта и обновляет их жизненный цикл.
/// </summary>
/// <remarks>
/// Не обращается к базе данных. Мутирует переданные <see cref="Position"/> напрямую через
/// доменные методы; вновь созданные позиции возвращаются в результате отдельно.
/// </remarks>
public static class PositionReconciler
{
    /// <summary>
    /// Сопоставляет наблюдение с текущими позициями аккаунта.
    /// </summary>
    /// <param name="exchangeAccountId">Аккаунт, к которому относится наблюдение.</param>
    /// <param name="trackedPositions">Текущие известные бизнес-позиции (любых аккаунтов).</param>
    /// <param name="observation">Результат наблюдения открытых позиций.</param>
    /// <param name="now">Текущее время, используемое для проверки свежести данных.</param>
    /// <param name="staleAfter">Допустимый возраст последнего подтверждённого наблюдения.</param>
    public static PositionReconciliationResult Reconcile(
        ExchangeAccountId exchangeAccountId,
        IReadOnlyCollection<Position> trackedPositions,
        IReadOnlyCollection<LatestClosedPositionSlot> latestClosedSlots,
        OpenPositionsObservation observation,
        DateTimeOffset now,
        TimeSpan staleAfter,
        bool applyObservation = true)
    {
        ArgumentNullException.ThrowIfNull(trackedPositions);
        ArgumentNullException.ThrowIfNull(latestClosedSlots);
        ArgumentNullException.ThrowIfNull(observation);

        var warnings = new List<string>();
        var changes = new List<PositionChange>();
        var newPositions = new List<Position>();
        var positionsToPersist = new HashSet<Position>();

        bool InScope(Position position) =>
            position.ExchangePositionKey.ExchangeAccountId == exchangeAccountId &&
            position.MarketCategory == observation.Category &&
            (observation.Symbol is null ||
             string.Equals(
                 position.ExchangePositionKey.InstrumentId.Value, observation.Symbol.Trim(),
                 StringComparison.OrdinalIgnoreCase));

        void RefreshAccountFreshness()
        {
            // Свежесть не зависит от category и symbol scope, но reconciliation не должна
            // изменять позицию, принадлежащую другому биржевому аккаунту. Закрытый lifecycle не
            // устаревает, а его последнее наблюдение может быть новее времени оценки другого scope.
            foreach (var position in trackedPositions.Concat(newPositions))
            {
                if (position.ExchangePositionKey.ExchangeAccountId != exchangeAccountId ||
                    position.TrackingState == PositionTrackingState.Closed)
                    continue;

                var staleChange = position.RefreshFreshness(now, staleAfter);
                if (staleChange is not null)
                {
                    changes.Add(staleChange);
                    if (trackedPositions.Contains(position))
                    {
                        positionsToPersist.Add(position);
                    }
                }
            }
        }

        if (!applyObservation)
        {
            RefreshAccountFreshness();
            return new PositionReconciliationResult(newPositions, changes, warnings)
            {
                PositionsToPersist = positionsToPersist.ToArray(),
                IsFullyReconciled = false,
            };
        }

        // Ответ, который старше активного lifecycle, не может подтверждать новое состояние или
        // отсутствие. Его данные игнорируются, но свежесть по-прежнему оценивается. Последнее изменение
        // истории (пометка Unknown или Stale) может быть новее последнего наблюдения, а история
        // append-only, поэтому более ранний ответ не записывается и после неё.
        var scopedActivePositions = trackedPositions
            .Where(position =>
                position.TrackingState != PositionTrackingState.Closed &&
                InScope(position))
            .ToArray();
        var hasNewerScopedObservation = scopedActivePositions
            .Any(position =>
                position.LastObservedAt > observation.ObservedAt ||
                position.Changes[^1].OccurredAt > observation.ObservedAt);
        if (hasNewerScopedObservation)
        {
            RefreshAccountFreshness();
            return new PositionReconciliationResult(newPositions, changes, warnings)
            {
                PositionsToPersist = positionsToPersist.ToArray(),
                IsFullyReconciled = false,
            };
        }

        if (observation.Status == OpenPositionsObservationStatus.Failed)
        {
            foreach (var position in trackedPositions)
            {
                if (position.TrackingState == PositionTrackingState.Closed || !InScope(position))
                    continue;

                if (observation.ObservedAt <= position.LastObservedAt)
                    continue;

                var change = position.MarkUnknown(observation.ObservedAt, PositionChangeCause.PositionsObservationFailed);
                if (change is not null)
                {
                    changes.Add(change);
                    positionsToPersist.Add(position);
                }
            }

            RefreshAccountFreshness();
            return new PositionReconciliationResult(newPositions, changes, warnings)
            {
                PositionsToPersist = positionsToPersist.ToArray(),
                IsFullyReconciled = false,
            };
        }

        // С новым наблюдением можно сопоставлять и обновлять только активные (не закрытые)
        // lifecycles. Закрытие любой стороны физического слота опровергает более старое открытие.
        var activeByKey = trackedPositions
            .Where(position =>
                position.TrackingState != PositionTrackingState.Closed &&
                InScope(position))
            .ToDictionary(position => position.ExchangePositionKey);

        var observedKeys = new HashSet<ExchangePositionKey>();
        var hasMappingIssues = false;
        // Равное время без совпадающего материального состояния не доказывает полноту:
        // снимок не новее persisted факта и не подтверждает противоречие или отсутствие.
        var hasEqualTimestampConflict = false;
        // Слоты, где REST одновременно показал взаимоисключающие наблюдения: не мутируем их.
        var ambiguousPhysicalSlots = new HashSet<(string Symbol, int PositionIdx)>(
            StringSymbolIdxComparer.Instance);

        // Фаза A1: идентичность физического слота сохраняется даже для отклонённых строк.
        // Строки без достоверно определённого ключа дают только глобальную деградацию полноты.
        var identifiedObservations =
            new List<(OpenPosition Observed, ExchangePositionKey Key, SettlementAsset? Settlement, bool Applicable)>();
        foreach (var observed in observation.Positions)
        {
            if (observed.Category != observation.Category)
            {
                hasMappingIssues = true;
                warnings.Add(
                    $"Skipped {observed.Symbol} ({observed.Category}): position category does not match observation category {observation.Category}.");
                continue;
            }

            if (!OpenPositionKeyMapper.TryMapKey(observed, exchangeAccountId, out var key, out var warning))
            {
                hasMappingIssues = true;
                if (warning is not null)
                    warnings.Add(warning);
                continue;
            }

            if (observation.Symbol is not null &&
                !string.Equals(key.InstrumentId.Value, observation.Symbol.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                hasMappingIssues = true;
                warnings.Add(
                    $"Skipped {observed.Symbol} ({observed.Category}): position symbol does not match observation symbol {observation.Symbol}.");
                continue;
            }

            // Актив расчёта неизменяем в пределах lifecycle. Отклонённая строка не применяется, но
            // её слот участвует в классификации конфликтов до любых бизнес-мутаций.
            if (observed.SettlementAsset is not { } observedSettlementAsset)
            {
                hasMappingIssues = true;
                warnings.Add($"Позиция {key} пропущена: актив расчёта не определён для области наблюдения.");
                identifiedObservations.Add((observed, key, null, Applicable: false));
                continue;
            }

            if (activeByKey.TryGetValue(key, out var trackedWithKey) &&
                trackedWithKey.SettlementAsset != observedSettlementAsset)
            {
                hasMappingIssues = true;
                warnings.Add(
                    $"Позиция {key} пропущена: наблюдаемый актив расчёта {observedSettlementAsset} не совпадает с активом расчёта существующей позиции {trackedWithKey.SettlementAsset}.");
                identifiedObservations.Add((observed, key, observedSettlementAsset, Applicable: false));
                continue;
            }

            identifiedObservations.Add((observed, key, observedSettlementAsset, Applicable: true));
        }

        // Фаза A2: противоречия сторон, дубликатов и отклонённых строк — по физическому слоту.
        var slotOwners = new Dictionary<(string Symbol, int PositionIdx), ExchangePositionKey>(
            StringSymbolIdxComparer.Instance);
        foreach (var (_, key, _, _) in identifiedObservations)
        {
            var slot = (key.InstrumentId.Value, key.PositionIdx);
            if (slotOwners.TryGetValue(slot, out var owner))
            {
                if (owner != key)
                {
                    ambiguousPhysicalSlots.Add(slot);
                    hasMappingIssues = true;
                    warnings.Add(
                        $"Skipped conflicting sides for physical slot {key.InstrumentId.Value} idx={key.PositionIdx}.");
                }
            }
            else
            {
                slotOwners[slot] = key;
            }
        }

        var slotsWithApplicable = new HashSet<(string Symbol, int PositionIdx)>(StringSymbolIdxComparer.Instance);
        var slotsWithRejected = new HashSet<(string Symbol, int PositionIdx)>(StringSymbolIdxComparer.Instance);
        foreach (var (_, key, _, applicable) in identifiedObservations)
        {
            var slot = (key.InstrumentId.Value, key.PositionIdx);
            if (applicable)
                slotsWithApplicable.Add(slot);
            else
                slotsWithRejected.Add(slot);
        }

        foreach (var slot in slotsWithRejected)
        {
            if (!slotsWithApplicable.Contains(slot) && !ambiguousPhysicalSlots.Contains(slot))
                continue;

            if (ambiguousPhysicalSlots.Add(slot))
            {
                hasMappingIssues = true;
                warnings.Add(
                    $"Skipped conflicting settlement asset presence for physical slot {slot.Symbol} idx={slot.PositionIdx}.");
            }
        }

        // Дубликаты одного ключа классифицируем до мутаций, включая отклонённые строки:
        // противоречащие материальное состояние или SettlementAsset делают слот неоднозначным;
        // идентичные применимые сохраняют консервативную неполноту без повторного lifecycle.
        var firstMaterialByKey = new Dictionary<ExchangePositionKey, PositionStateSnapshot>();
        var firstSettlementByKey = new Dictionary<ExchangePositionKey, SettlementAsset?>();
        var firstApplicableByKey = new Dictionary<ExchangePositionKey, bool>();
        var applicableObservations = new List<(OpenPosition Observed, ExchangePositionKey Key, SettlementAsset Settlement)>();
        foreach (var (observed, key, observedSettlementAsset, applicable) in identifiedObservations)
        {
            var slot = (key.InstrumentId.Value, key.PositionIdx);
            if (ambiguousPhysicalSlots.Contains(slot))
                continue;

            var material = ToMaterialSnapshot(observed);
            if (firstMaterialByKey.TryGetValue(key, out var firstMaterial))
            {
                hasMappingIssues = true;
                var settlementConflicts = firstSettlementByKey[key] != observedSettlementAsset;
                var applicabilityConflicts = firstApplicableByKey[key] != applicable;
                if (!firstMaterial.HasSameMaterialStateAs(material) ||
                    settlementConflicts ||
                    applicabilityConflicts)
                {
                    ambiguousPhysicalSlots.Add(slot);
                    warnings.Add(
                        settlementConflicts || applicabilityConflicts
                            ? $"Skipped conflicting settlement asset duplicate for physical slot {key.InstrumentId.Value} idx={key.PositionIdx}."
                            : $"Skipped conflicting duplicate exchange position key for physical slot {key.InstrumentId.Value} idx={key.PositionIdx}.");
                }
                else
                {
                    warnings.Add($"Duplicate exchange position key observed and skipped: {key}.");
                }

                continue;
            }

            firstMaterialByKey[key] = material;
            firstSettlementByKey[key] = observedSettlementAsset;
            firstApplicableByKey[key] = applicable;
            if (applicable && observedSettlementAsset is { } settlement)
                applicableObservations.Add((observed, key, settlement));
        }

        // Противоречащий дубликат мог попасть в applicable до обнаружения второй строки.
        applicableObservations.RemoveAll(item =>
            ambiguousPhysicalSlots.Contains((item.Key.InstrumentId.Value, item.Key.PositionIdx)));

        // Фаза A: все причины запрета закрытий и смены стороны фиксируются до создания
        // противоположного lifecycle — итог не зависит от порядка REST-строк.
        var blockedNewKeys = new HashSet<ExchangePositionKey>();
        foreach (var (_, key, _) in applicableObservations)
        {
            if (activeByKey.ContainsKey(key) || blockedNewKeys.Contains(key))
                continue;

            var latestClosedAt = latestClosedSlots
                .Where(slot =>
                    slot.Slot.PositionIdx == key.PositionIdx &&
                    string.Equals(
                        slot.Slot.InstrumentId.Value,
                        key.InstrumentId.Value,
                        StringComparison.OrdinalIgnoreCase))
                .Select(slot => (DateTimeOffset?)slot.ClosedAt)
                .Max();

            if (latestClosedAt is { } closedAt && observation.ObservedAt <= closedAt)
            {
                hasMappingIssues = true;
                blockedNewKeys.Add(key);
                warnings.Add(
                    $"Skipped {key}: observation at {observation.ObservedAt:O} is not newer than the previous lifecycle closure at {closedAt:O}.");
                continue;
            }

            var activeOnSlot = trackedPositions
                .Where(position =>
                    position.TrackingState != PositionTrackingState.Closed &&
                    PhysicalPositionSlot.Matches(position, key, observation.Category) &&
                    position.ExchangePositionKey != key)
                .ToArray();
            if (activeOnSlot.Length == 0)
                continue;

            var latestActiveObservedAt = activeOnSlot.Max(position => position.LastObservedAt);
            if (observation.ObservedAt < latestActiveObservedAt)
            {
                hasMappingIssues = true;
                blockedNewKeys.Add(key);
                warnings.Add(
                    $"Skipped {key}: observation at {observation.ObservedAt:O} is older than the active lifecycle on the same physical slot at {latestActiveObservedAt:O}.");
                continue;
            }

            if (observation.ObservedAt == latestActiveObservedAt)
            {
                hasEqualTimestampConflict = true;
                blockedNewKeys.Add(key);
                warnings.Add(
                    $"Skipped {key}: equal-timestamp conflict with an active lifecycle on the same physical slot.");
            }
        }

        // Смена стороны допустима только после полного решения о закрытиях по снимку.
        foreach (var (_, key, _) in applicableObservations)
        {
            if (activeByKey.ContainsKey(key) || blockedNewKeys.Contains(key))
                continue;

            var activeOnSlot = trackedPositions
                .Where(position =>
                    position.TrackingState != PositionTrackingState.Closed &&
                    PhysicalPositionSlot.Matches(position, key, observation.Category) &&
                    position.ExchangePositionKey != key)
                .ToArray();
            if (activeOnSlot.Length == 0)
                continue;

            if (observation.Status != OpenPositionsObservationStatus.Complete || hasMappingIssues)
            {
                hasMappingIssues = true;
                blockedNewKeys.Add(key);
                warnings.Add(
                    $"Skipped {key}: cannot replace an active lifecycle on the same physical slot without a consistent complete observation.");
            }
        }

        // Фаза B: применение уже зафиксированных решений.
        foreach (var (observed, key, observedSettlementAsset) in applicableObservations)
        {
            if (!observedKeys.Add(key))
                continue;

            if (activeByKey.TryGetValue(key, out var existing))
            {
                if (observation.ObservedAt < existing.LastObservedAt)
                    continue;

                if (observation.ObservedAt == existing.LastObservedAt)
                {
                    // Совпадающий Active-повтор идемпотентен; Unknown/Stale или иной материал —
                    // неподтверждённый конфликт порядка.
                    if (existing.TrackingState != PositionTrackingState.Active ||
                        !HasSameMaterialState(existing, observed))
                    {
                        hasEqualTimestampConflict = true;
                    }

                    continue;
                }

                positionsToPersist.Add(existing);
                var change = existing.ApplyObservation(
                    observed.Size,
                    observation.ObservedAt,
                    observed.AvgPrice,
                    observed.PositionValue,
                    observed.Leverage,
                    observed.MarkPrice,
                    observed.BreakEvenPrice,
                    observed.LiquidationPrice,
                    observed.UnrealizedPnl,
                    observed.TakeProfit,
                    observed.StopLoss,
                    observed.TrailingStop,
                    PositionChangeCause.ExchangeObservation,
                    displayEntryPrice: observed.DisplayEntryPrice);
                if (change is not null)
                    changes.Add(change);
            }
            else if (!blockedNewKeys.Contains(key))
            {
                var created = Position.Create(
                    key,
                    observed.Category,
                    observedSettlementAsset,
                    observed.Size,
                    observation.ObservedAt,
                    observation.ObservedAt,
                    observed.AvgPrice,
                    observed.PositionValue,
                    observed.Leverage,
                    observed.MarkPrice,
                    observed.BreakEvenPrice,
                    observed.LiquidationPrice,
                    observed.UnrealizedPnl,
                    observed.TakeProfit,
                    observed.StopLoss,
                    observed.TrailingStop,
                    displayEntryPrice: observed.DisplayEntryPrice);
                newPositions.Add(created);
                changes.AddRange(created.Changes);
            }
        }

        // Наблюдение Complete может подтверждать отсутствие (и тем самым закрытие), только если оно охватывает
        // свою область без неразрешённой неоднозначности mapping. Partial-наблюдения и Complete-наблюдения,
        // ухудшенные из-за несопоставимых или дублирующихся записей, никогда не закрывают позицию.
        var canInferClosed = observation.Status == OpenPositionsObservationStatus.Complete && !hasMappingIssues;
        var missingCause = canInferClosed
            ? PositionChangeCause.MissingFromCompleteObservation
            : PositionChangeCause.PartialObservation;

        foreach (var position in trackedPositions)
        {
            if (position.TrackingState == PositionTrackingState.Closed || !InScope(position))
                continue;

            if (observedKeys.Contains(position.ExchangePositionKey))
                continue;

            var positionSlot = (
                position.ExchangePositionKey.InstrumentId.Value,
                position.ExchangePositionKey.PositionIdx);
            if (ambiguousPhysicalSlots.Contains(positionSlot))
            {
                continue;
            }

            if (observation.ObservedAt < position.LastObservedAt)
                continue;

            if (observation.ObservedAt == position.LastObservedAt)
            {
                // Пустой Complete при равном времени не доказывает отсутствие активной позиции.
                // Противоположная сторона того же слота при равном времени тоже не применяется.
                hasEqualTimestampConflict = true;
                continue;
            }

            var change = canInferClosed
                ? position.Close(observation.ObservedAt, missingCause)
                : position.MarkUnknown(observation.ObservedAt, missingCause);
            if (change is not null)
            {
                changes.Add(change);
                positionsToPersist.Add(position);
            }
        }

        RefreshAccountFreshness();
        return new PositionReconciliationResult(newPositions, changes, warnings)
        {
            PositionsToPersist = positionsToPersist.ToArray(),
            IsFullyReconciled = canInferClosed && !hasEqualTimestampConflict,
        };
    }

    /// <summary>
    /// Сравнивает существенные поля по той же семантике, что <see cref="PositionStateSnapshot.HasSameMaterialStateAs"/>.
    /// </summary>
    private static bool HasSameMaterialState(Position position, OpenPosition observed) =>
        ToMaterialSnapshot(position).HasSameMaterialStateAs(ToMaterialSnapshot(observed));

    private static PositionStateSnapshot ToMaterialSnapshot(Position position) =>
        new(
            position.Size,
            position.AverageEntryPrice,
            position.PositionValue,
            position.Leverage,
            position.MarkPrice,
            position.BreakEvenPrice,
            position.LiquidationPrice,
            position.UnrealizedPnl,
            position.TakeProfit,
            position.StopLoss,
            position.TrailingStop);

    private static PositionStateSnapshot ToMaterialSnapshot(OpenPosition observed) =>
        new(
            observed.Size,
            observed.AvgPrice,
            observed.PositionValue,
            observed.Leverage,
            observed.MarkPrice,
            observed.BreakEvenPrice,
            observed.LiquidationPrice,
            observed.UnrealizedPnl,
            observed.TakeProfit,
            observed.StopLoss,
            observed.TrailingStop);

    private sealed class StringSymbolIdxComparer : IEqualityComparer<(string Symbol, int PositionIdx)>
    {
        public static StringSymbolIdxComparer Instance { get; } = new();

        public bool Equals((string Symbol, int PositionIdx) x, (string Symbol, int PositionIdx) y) =>
            x.PositionIdx == y.PositionIdx &&
            string.Equals(x.Symbol, y.Symbol, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Symbol, int PositionIdx) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Symbol),
                obj.PositionIdx);
    }
}
