using FluentAssertions;
using Xunit;

namespace Intelligence.TradeSystem.MarketIntelligence.Tests.Analysis;

/// <summary>
/// Unit-тесты для <see cref="TradeFlowPressureScoreAdjuster"/>.
///
/// Проверяемые сценарии:
///   1.  Устаревший tradeFlow (age > maxAge)              → score ≤ 0.50
///   2.  Сильно устаревший снимок (age > maxAge × 2)       → score ≤ 0.25
///   3.  Окно &lt; 10 s                                      → score ≤ 0.25
///   4.  Окно ∈ [10, 30) s                                → score ≤ 0.35
///   5.  Окно ∈ [30, 60) s                                → score ≤ 0.50
///   6.  Общий объём &lt; 1 BTC                             → score ≤ 0.35
///   7.  Общий объём ∈ [1, 3) BTC                         → score ≤ 0.50
///   8.  Конфликт: orderBookScore &lt; 0                     → score ≤ 0.50
///   9.  Конфликт + короткое окно (&lt; 30 s)                → score ≤ 0.25
///   10. Отрицательная исходная оценка с ограничениями     → знак сохраняется
///   11. Исходная оценка ниже активного ограничения        → значение score не изменяется
///   12. Чистый сценарий: все условия выполнены            → значение score не изменяется
///   13. Составление: строгое ограничение побеждает
///   14. Регрессия: устаревший BTCUSDT-подобный снимок + короткое окно + конфликт → score ≤ 0.25
/// </summary>
public sealed class TradeFlowPressureScoreAdjusterTests
{
    private const long DefaultMaxAgeMs = TradeFlowPressureScoreAdjuster.DefaultMaxTradeFlowAgeMs; // 5_000

    // --- 1–2. Ограничения по актуальности ---------------------------------------

    public static TheoryData<int, decimal> StalenessCaps => new()
    {
        { -7_000, 0.50m },   // age > maxAge, но < maxAge×2 → StaleCap
        { -25_000, 0.25m },  // age > maxAge×2 → VeryStaleCap
    };

    [Theory]
    [MemberData(nameof(StalenessCaps))]
    public void Staleness_Caps_Score_Based_On_Age(int windowEndOffsetMs, decimal expectedCap)
    {
        var now = DateTimeOffset.UtcNow;
        var tradeFlow = CreateTradeFlow(
            windowEnd: now.AddMilliseconds(windowEndOffsetMs),
            windowStart: now.AddMilliseconds(windowEndOffsetMs - 300_000),
            buyVolume: 50m, sellVolume: 50m);

        var result = TradeFlowPressureScoreAdjuster.ApplyCaps(
            rawScore: 1m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: 0m,
            capturedAtUtc: now,
            maxTradeFlowAgeMs: DefaultMaxAgeMs);

        result.Should().BeLessThanOrEqualTo(expectedCap);
    }

    // --- 3–5. Ограничения по длительности окна ----------------------------------

    public static TheoryData<int, decimal> WindowCaps => new()
    {
        { 8, 0.25m },   // < 10 s
        { 20, 0.35m },  // [10, 30) s
        { 45, 0.50m },  // [30, 60) s
    };

    [Theory]
    [MemberData(nameof(WindowCaps))]
    public void Window_Caps_Score_Based_On_Duration(int windowSeconds, decimal expectedCap)
    {
        var now = DateTimeOffset.UtcNow;
        var tradeFlow = CreateFreshTradeFlow(now, windowSeconds: windowSeconds, buyVolume: 50m, sellVolume: 50m);

        var result = TradeFlowPressureScoreAdjuster.ApplyCaps(
            rawScore: 1m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: 0m,
            capturedAtUtc: now);

        result.Should().BeLessThanOrEqualTo(expectedCap);
    }

    // --- 6–7. Ограничения по объёму ---------------------------------------------

    public static TheoryData<decimal, decimal, decimal> VolumeCaps => new()
    {
        { 0.872m, 0.1m, 0.35m },  // total < 1 BTC
        { 1.5m, 0.8m, 0.50m },    // total 2.3 BTC ∈ [1, 3)
    };

    [Theory]
    [MemberData(nameof(VolumeCaps))]
    public void Volume_Caps_Score_Based_On_TotalVolume(decimal buyVolume, decimal sellVolume, decimal expectedCap)
    {
        var now = DateTimeOffset.UtcNow;
        var tradeFlow = CreateFreshTradeFlow(now, windowSeconds: 300,
            buyVolume: buyVolume, sellVolume: sellVolume);

        var result = TradeFlowPressureScoreAdjuster.ApplyCaps(
            rawScore: 1m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: 0m,
            capturedAtUtc: now);

        result.Should().BeLessThanOrEqualTo(expectedCap);
    }

    // --- 8. Конфликт: obScore < 0 -----------------------------------------------

    [Fact]
    public void Conflict_With_OrderBook_Caps_Score_At_0_50()
    {
        var now = DateTimeOffset.UtcNow;
        // Длинное окно, большой объём, свежие данные → применяется только ограничение конфликта
        var tradeFlow = CreateFreshTradeFlow(now, windowSeconds: 300, buyVolume: 50m, sellVolume: 50m);

        var result = TradeFlowPressureScoreAdjuster.ApplyCaps(
            rawScore: 1m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: -0.5m,
            capturedAtUtc: now);

        result.Should().BeLessThanOrEqualTo(0.50m);
    }

    // --- 9. Конфликт + короткое окно < 30 s ----------------------------------

    [Fact]
    public void Conflict_And_Short_Window_Caps_Score_At_0_25()
    {
        var now = DateTimeOffset.UtcNow;
        var tradeFlow = CreateFreshTradeFlow(now, windowSeconds: 20, buyVolume: 50m, sellVolume: 50m);

        var result = TradeFlowPressureScoreAdjuster.ApplyCaps(
            rawScore: 1m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: -0.3m,
            capturedAtUtc: now);

        result.Should().BeLessThanOrEqualTo(0.25m);
    }

    // --- 10. Отрицательная исходная оценка — знак сохраняется ------------------

    [Fact]
    public void Negative_RawScore_Preserves_Sign_After_Cap()
    {
        var now = DateTimeOffset.UtcNow;
        var tradeFlow = CreateFreshTradeFlow(now, windowSeconds: 8, buyVolume: 50m, sellVolume: 50m);

        var result = TradeFlowPressureScoreAdjuster.ApplyCaps(
            rawScore: -1m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: 0m,
            capturedAtUtc: now);

        result.Should().BeNegative();
        result.Should().BeGreaterThanOrEqualTo(-0.25m);
    }

    // --- 11. Исходная оценка ниже действующего ограничения — оценка не изменяется -

    [Fact]
    public void Score_Below_Cap_Is_Not_Changed()
    {
        var now = DateTimeOffset.UtcNow;
        // Window = 8 s → ограничение = 0.25; raw = 0.2 < 0.25 → значение не меняется
        var tradeFlow = CreateFreshTradeFlow(now, windowSeconds: 8, buyVolume: 50m, sellVolume: 50m);

        var result = TradeFlowPressureScoreAdjuster.ApplyCaps(
            rawScore: 0.2m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: 0m,
            capturedAtUtc: now);

        result.Should().Be(0.2m);
    }

    // --- 12. Чистый сценарий — ограничения не применяются -----------------------

    [Fact]
    public void Clean_Scenario_Allows_Full_Score()
    {
        var now = DateTimeOffset.UtcNow;
        // Свежие данные, окно >= 300 s, volume >= 3 BTC, конфликт отсутствует
        var tradeFlow = CreateFreshTradeFlow(now, windowSeconds: 300, buyVolume: 10m, sellVolume: 5m);

        var result = TradeFlowPressureScoreAdjuster.ApplyCaps(
            rawScore: 1m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: 0.3m,
            capturedAtUtc: now);

        result.Should().Be(1m);
    }

    // --- 13. Композиция: применяется самое строгое ограничение ------------------

    [Fact]
    public void Strictest_Cap_Wins_When_Multiple_Caps_Apply()
    {
        // ограничение актуальности = 0.50, короткое окно (8 s) = 0.25, volume (<1) = 0.35, конфликт = 0.50
        // strictest = 0.25
        var now = DateTimeOffset.UtcNow;
        var tradeFlow = CreateTradeFlow(
            windowEnd: now.AddMilliseconds(-12_000),           // stale
            windowStart: now.AddMilliseconds(-12_000 - 8_000), // окно = 8 s
            buyVolume: 0.872m, sellVolume: 0.1m);              // total < 1 BTC

        var result = TradeFlowPressureScoreAdjuster.ApplyCaps(
            rawScore: 1m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: -0.3m, // conflict
            capturedAtUtc: now,
            maxTradeFlowAgeMs: DefaultMaxAgeMs);

        result.Should().BeLessThanOrEqualTo(0.25m);
    }

    // --- 14. Регрессия: снимок в стиле BTCUSDT -------------------------------

    [Fact]
    public void Regression_BTCUSDT_Like_Stale_Short_Conflict_Caps_At_0_25()
    {
        // buyVolume = 0.872, sellVolume = 0.1
        // deltaPct ≈ 79% → raw = 1 (после clamp и floor AggressiveBuyPressure в assembler)
        // WindowDuration = 8 s
        // tradeFlowAgeMs = 5824, maxTradeFlowAgeMs = 5000
        // orderBookPressureScore < 0 (AskDominant)
        var maxAgeMs = 5_000L;
        var now = DateTimeOffset.UtcNow;
        var windowEnd = now.AddMilliseconds(-5_824);
        var windowStart = windowEnd.AddSeconds(-8);
        var tradeFlow = CreateTradeFlow(
            windowEnd: windowEnd,
            windowStart: windowStart,
            buyVolume: 0.872m, sellVolume: 0.1m);

        // Ограничения:
        //   актуальность: ageMs=5824 > maxAge=5000 → ограничение=0.50
        //   окно:        8 s < 10 s               → ограничение=0.25
        //   объём:       0.972 < 1 BTC             → ограничение=0.35
        //   конфликт: obScore<0, окно<30s → conflictWithWeakness ограничение=0.25
        // Самое строгое ограничение: 0.25

        var result = TradeFlowPressureScoreAdjuster.ApplyCaps(
            rawScore: 1m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: -0.3m,
            capturedAtUtc: now,
            maxTradeFlowAgeMs: maxAgeMs);

        result.Should().BeLessThanOrEqualTo(0.25m, because: "BTCUSDT-regression: stale+short window+conflict");
    }

    // --- Unit-тесты ComputeWindowCap ------------------------------------------

    public static TheoryData<double, decimal> WindowCapBoundaries => new()
    {
        { 0, 0.25m },
        { 5, 0.25m },
        { 9.9, 0.25m },
        { 10, 0.35m },
        { 29.9, 0.35m },
        { 30, 0.50m },
        { 59.9, 0.50m },
        { 60, 1.0m },
        { 300, 1.0m },
    };

    [Theory]
    [MemberData(nameof(WindowCapBoundaries))]
    public void ComputeWindowCap_Returns_Expected_Cap(double windowSeconds, decimal expectedCap)
    {
        TradeFlowPressureScoreAdjuster.ComputeWindowCap(windowSeconds).Should().Be(expectedCap);
    }

    // --- Unit-тесты ComputeVolumeCap ------------------------------------------

    public static TheoryData<decimal, decimal> VolumeCapBoundaries => new()
    {
        { 0m, 0.35m },
        { 0.5m, 0.35m },
        { 0.999m, 0.35m },
        { 1.0m, 0.50m },
        { 2.999m, 0.50m },
        { 3.0m, 1.0m },
        { 100m, 1.0m },
    };

    [Theory]
    [MemberData(nameof(VolumeCapBoundaries))]
    public void ComputeVolumeCap_Returns_Expected_Cap(decimal totalVolume, decimal expectedCap)
    {
        TradeFlowPressureScoreAdjuster.ComputeVolumeCap(totalVolume).Should().Be(expectedCap);
    }

    // --- Unit-тесты HasOrderBookConflict --------------------------------------

    [Theory]
    [InlineData(1, -0.1, true)]   // tf положительный, ob отрицательный → conflict
    [InlineData(-1, 0.1, true)]   // tf отрицательный, ob положительный → conflict
    [InlineData(1, 0.1, false)]   // одинаковый знак
    [InlineData(-1, -0.1, false)] // одинаковый знак
    [InlineData(0, -0.5, false)]  // tf = 0 → conflict отсутствует
    [InlineData(1, 0, false)]     // ob = 0 → conflict отсутствует
    public void HasOrderBookConflict_Detects_Conflict(decimal tfScore, decimal obScore, bool expected)
    {
        TradeFlowPressureScoreAdjuster.HasOrderBookConflict(tfScore, obScore).Should().Be(expected);
    }

    // --- Unit-тесты ApplyCapToScore -------------------------------------------

    [Theory]
    [InlineData(1, 0.25, 0.25)]    // положительное значение — cap применяется
    [InlineData(-1, 0.25, -0.25)]  // отрицательное значение — cap применяется с сохранением знака
    [InlineData(0.2, 0.25, 0.2)]   // ниже cap — без изменений
    [InlineData(-0.2, 0.25, -0.2)] // ниже cap — без изменений (отрицательное значение)
    [InlineData(0, 0.25, 0)]       // ноль остаётся нулём
    public void ApplyCapToScore_Applies_Cap_With_Sign_Preservation(
        decimal rawScore, decimal cap, decimal expected)
    {
        TradeFlowPressureScoreAdjuster.ApplyCapToScore(rawScore, cap).Should().Be(expected);
    }

    // --- Тесты тегов качества --------------------------------------------------

    [Fact]
    public void ComputeQualityTags_Returns_Expected_Tags_For_Regression_Scenario()
    {
        var maxAgeMs = 5_000L;
        var now = DateTimeOffset.UtcNow;
        var windowEnd = now.AddMilliseconds(-5_824);
        var windowStart = windowEnd.AddSeconds(-8);
        var tradeFlow = CreateTradeFlow(
            windowEnd: windowEnd,
            windowStart: windowStart,
            buyVolume: 0.872m, sellVolume: 0.1m);

        var tags = TradeFlowPressureScoreAdjuster.ComputeQualityTags(
            rawScore: 1m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: -0.3m,
            capturedAtUtc: now,
            maxTradeFlowAgeMs: maxAgeMs);

        tags.Should().Contain(MarketTagConstants.StaleTradeFlow);
        tags.Should().Contain(MarketTagConstants.ShortTradeFlowWindow);
        tags.Should().Contain(MarketTagConstants.OrderBookTradeFlowConflict);
        tags.Should().Contain(MarketTagConstants.WeakTradeFlowConfirmation);
    }

    [Fact]
    public void ComputeQualityTags_Returns_Empty_For_Clean_Scenario()
    {
        var now = DateTimeOffset.UtcNow;
        var tradeFlow = CreateFreshTradeFlow(now, windowSeconds: 300, buyVolume: 10m, sellVolume: 5m);

        var tags = TradeFlowPressureScoreAdjuster.ComputeQualityTags(
            rawScore: 0.8m,
            tradeFlow: tradeFlow,
            orderBookPressureScore: 0.3m,
            capturedAtUtc: now);

        tags.Should().NotContain(MarketTagConstants.StaleTradeFlow);
        tags.Should().NotContain(MarketTagConstants.ShortTradeFlowWindow);
        tags.Should().NotContain(MarketTagConstants.OrderBookTradeFlowConflict);
        tags.Should().NotContain(MarketTagConstants.WeakTradeFlowConfirmation);
    }

    // --- Вспомогательные методы ------------------------------------------------

    /// <summary>
    /// Создаёт TradeFlowSnapshot, свежий (windowEnd == capturedAtUtc),
    /// с заданными длиной окна и объёмами.
    /// </summary>
    private static TradeFlowSnapshot CreateFreshTradeFlow(
        DateTimeOffset capturedAtUtc,
        double windowSeconds,
        decimal buyVolume,
        decimal sellVolume)
    {
        var windowEnd = capturedAtUtc;
        var windowStart = windowEnd.AddSeconds(-windowSeconds);
        return CreateTradeFlow(windowEnd, windowStart, buyVolume, sellVolume);
    }

    private static TradeFlowSnapshot CreateTradeFlow(
        DateTimeOffset windowEnd,
        DateTimeOffset windowStart,
        decimal buyVolume,
        decimal sellVolume)
    {
        var totalVolume = buyVolume + sellVolume;
        var deltaVolume = buyVolume - sellVolume;
        var deltaPct = totalVolume == 0m ? 0m : deltaVolume / totalVolume * 100m;

        return new TradeFlowSnapshot
        {
            WindowStartUtc = windowStart,
            WindowEndUtc = windowEnd,
            BuyVolume = buyVolume,
            SellVolume = sellVolume,
            DeltaVolume = deltaVolume,
            DeltaPct = deltaPct,
            TotalTrades = 10,
            BuyTrades = 7,
            SellTrades = 3,
            AvgTradeSize = totalVolume / 10m,
            MaxTradeSize = buyVolume,
            HasAggressiveBuyPressure = deltaPct > 10m,
            HasAggressiveSellPressure = deltaPct < -10m,
        };
    }
}
