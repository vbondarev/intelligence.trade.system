
namespace Intelligence.TradeSystem.MarketIntelligence.Tests.Analysis.Timeframes;

/// <summary>
/// Unit-тесты для <see cref="LevelStrengthLabelMapper"/>.
/// Покрывают все пути: null → Unavailable, граничные значения, консистентность.
/// </summary>
public sealed class LevelStrengthLabelMapperTests
{
    // ─── Null → Unavailable ──────────────────────────────────────────────────

    [Fact]
    public void Null_Strength_Returns_Unavailable()
    {
        LevelStrengthLabelMapper.Map(null)
            .Should().Be(LevelStrengthLabel.Unavailable,
                because: "null strength → источник не поддерживает оценку → Unavailable");
    }

    // ─── Покрытие порогов ─────────────────────────────────────────────────────

    [Fact]
    public void Strength_1_0_Returns_Strong()
    {
        LevelStrengthLabelMapper.Map(1.0m)
            .Should().Be(LevelStrengthLabel.Strong,
                because: "1.0 — максимальная нормализованная сила → Strong");
    }

    [Fact]
    public void Strength_At_StrongThreshold_Returns_Strong()
    {
        LevelStrengthLabelMapper.Map(LevelStrengthLabelMapper.StrongThreshold)
            .Should().Be(LevelStrengthLabel.Strong,
                because: "strength == StrongThreshold (0.70) должна быть включительной нижней границей Strong");
    }

    [Fact]
    public void Strength_Just_Below_StrongThreshold_Returns_Moderate()
    {
        LevelStrengthLabelMapper.Map(LevelStrengthLabelMapper.StrongThreshold - 0.0001m)
            .Should().Be(LevelStrengthLabel.Moderate,
                because: "strength чуть ниже 0.70 → Moderate");
    }

    [Fact]
    public void Strength_At_ModerateThreshold_Returns_Moderate()
    {
        LevelStrengthLabelMapper.Map(LevelStrengthLabelMapper.ModerateThreshold)
            .Should().Be(LevelStrengthLabel.Moderate,
                because: "strength == ModerateThreshold (0.40) должна быть включительной нижней границей Moderate");
    }

    [Fact]
    public void Strength_Just_Below_ModerateThreshold_Returns_Weak()
    {
        LevelStrengthLabelMapper.Map(LevelStrengthLabelMapper.ModerateThreshold - 0.0001m)
            .Should().Be(LevelStrengthLabel.Weak,
                because: "strength чуть ниже 0.40 → Weak");
    }

    [Fact]
    public void Strength_Zero_Returns_Weak()
    {
        LevelStrengthLabelMapper.Map(0m)
            .Should().Be(LevelStrengthLabel.Weak,
                because: "strength = 0 → минимально возможная сила → Weak");
    }

    // ─── Семантические сценарии ───────────────────────────────────────────────

    [Fact]
    public void Dominant_Level_Returns_Strong()
    {
        // Нормализованный кластер = 1.0 (доминирующий), метка Strong
        LevelStrengthLabelMapper.Map(1.0m)
            .Should().Be(LevelStrengthLabel.Strong,
                because: "доминирующий кластер strength=1.0 → Strong");
    }

    [Fact]
    public void Secondary_Level_At_Half_Volume_Returns_Weak()
    {
        // Вторичный кластер ≈ 35% от доминирующего → Weak (< 0.40)
        LevelStrengthLabelMapper.Map(0.35m)
            .Should().Be(LevelStrengthLabel.Weak,
                because: "strength=0.35 < ModerateThreshold=0.40 → Weak");
    }

    // ─── Проверка граничных значений ─────────────────────────────────────────

    public static TheoryData<decimal, string> StrengthLabels => new()
    {
        { 0.70m, "Strong" },
        { 0.85m, "Strong" },
        { 1.00m, "Strong" },
        { 0.40m, "Moderate" },
        { 0.55m, "Moderate" },
        { 0.699m, "Moderate" },
        { 0.00m, "Weak" },
        { 0.20m, "Weak" },
        { 0.399m, "Weak" },
    };

    [Theory]
    [MemberData(nameof(StrengthLabels))]
    public void Maps_Strength_To_Correct_Label(decimal strength, string expectedLabel)
    {
        var label = LevelStrengthLabelMapper.Map(strength);

        label.ToString().Should().Be(expectedLabel,
            because: $"strength={strength} должна давать метку {expectedLabel}");
    }

    // ─── Консистентность: Unavailable ←→ null ────────────────────────────────

    [Theory]
    [InlineData(0.0, false)]
    [InlineData(0.5, false)]
    [InlineData(1.0, false)]
    public void Unavailable_IFF_Strength_Is_Null(double strengthDouble, bool expectUnavailable)
    {
        var strength = (decimal)strengthDouble;
        var label = LevelStrengthLabelMapper.Map(strength);

        var isUnavailable = label == LevelStrengthLabel.Unavailable;
        isUnavailable.Should().Be(expectUnavailable,
            because: $"Unavailable ←→ strength is null; strength={strength}");
    }

    [Fact]
    public void Non_Null_Strength_Never_Returns_Unavailable()
    {
        foreach (var strength in new[] { 0m, 0.1m, 0.39m, 0.4m, 0.69m, 0.7m, 1.0m })
        {
            LevelStrengthLabelMapper.Map(strength)
                .Should().NotBe(LevelStrengthLabel.Unavailable,
                    because: $"ненулевое strength={strength} не должно давать Unavailable");
        }
    }
}
