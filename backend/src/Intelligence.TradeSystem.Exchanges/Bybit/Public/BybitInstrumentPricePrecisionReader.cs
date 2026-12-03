using System.Threading.Channels;
using Bybit.Net.Enums;
using Bybit.Net.Interfaces.Clients;
using Intelligence.TradeSystem.Application.Market.Positions;
using Intelligence.TradeSystem.Application.Portfolio;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Exchanges.Bybit.ClientFactory;
using Intelligence.TradeSystem.Exchanges.Bybit.PrivateAccounts;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Intelligence.TradeSystem.Exchanges.Bybit.Public;

internal sealed partial class BybitInstrumentPricePrecisionReader : BackgroundService, IInstrumentPricePrecisionReader
{
    private const int Capacity = 2048;
    private static readonly TimeSpan AttemptBudget = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan RequestBudget = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PrecisionLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan FailureLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RateLimitCooldown = TimeSpan.FromMinutes(10);

    private readonly IBybitRestClient client;
    private readonly TimeProvider clock;
    private readonly ILogger<BybitInstrumentPricePrecisionReader> logger;
    private readonly object sync = new();
    private readonly MemoryCache results = new(new MemoryCacheOptions { SizeLimit = Capacity });
    private readonly Dictionary<InstrumentKey, Attempt> pending = new();
    private readonly Channel<Attempt> queue = Channel.CreateBounded<Attempt>(2);
    private long? rateLimitedAt;
    private bool stopping;
    private int disposed;

    public BybitInstrumentPricePrecisionReader(
        TimeProvider clock,
        ILogger<BybitInstrumentPricePrecisionReader> logger)
        : this(BybitClientFactory.CreateInstrumentPricePrecisionClient(), clock, logger)
    {
    }

    internal BybitInstrumentPricePrecisionReader(
        IBybitRestClient client,
        TimeProvider clock,
        ILogger<BybitInstrumentPricePrecisionReader> logger)
    {
        this.client = client;
        this.clock = clock;
        this.logger = logger;
    }

    public InstrumentPricePrecision Read(ExchangeId exchange, MarketCategory category, string symbol)
    {
        if (exchange != ExchangeId.Bybit
            || category is not (MarketCategory.Linear or MarketCategory.Inverse)
            || string.IsNullOrWhiteSpace(symbol))
        {
            return InstrumentPricePrecision.Unavailable;
        }

        var key = new InstrumentKey(exchange, category, symbol.Trim().ToUpperInvariant());
        lock (sync)
        {
            if (stopping)
            {
                return InstrumentPricePrecision.Unavailable;
            }

            if (results.TryGetValue<CompletedAttempt>(key, out var completed))
            {
                if (clock.GetElapsedTime(completed.RecordedAt) < completed.Lifetime)
                {
                    return completed.Precision;
                }

                results.Remove(key);
            }

            if (pending.TryGetValue(key, out var existing))
            {
                if (clock.GetElapsedTime(existing.StartedAt) < AttemptBudget)
                {
                    return InstrumentPricePrecision.Pending;
                }

                CompleteLocked(existing, InstrumentPricePrecision.Unavailable, FailureLifetime);
                return InstrumentPricePrecision.Unavailable;
            }

            if (RemainingCooldown() > TimeSpan.Zero)
            {
                return InstrumentPricePrecision.Unavailable;
            }

            var attempt = new Attempt(key, clock.GetTimestamp());
            pending.Add(key, attempt);
            if (!queue.Writer.TryWrite(attempt))
            {
                pending.Remove(key);
                return InstrumentPricePrecision.Unavailable;
            }

            return InstrumentPricePrecision.Pending;
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(ConsumeAsync(stoppingToken), ConsumeAsync(stoppingToken));

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        CloseQueue();
        return base.StopAsync(cancellationToken);
    }

    public override void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        CloseQueue();
        base.Dispose();
        client.Dispose();
        results.Dispose();
    }

    private void CloseQueue()
    {
        lock (sync)
        {
            stopping = true;
            queue.Writer.TryComplete();
            pending.Clear();
            while (queue.Reader.TryRead(out _))
            {
            }
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        await foreach (var attempt in queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            var budget = GetRequestBudget(attempt);
            if (budget > TimeSpan.Zero)
            {
                await LoadAsync(attempt, budget, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private TimeSpan GetRequestBudget(Attempt attempt)
    {
        lock (sync)
        {
            if (!IsCurrentLocked(attempt))
            {
                return TimeSpan.Zero;
            }

            var remaining = AttemptBudget - clock.GetElapsedTime(attempt.StartedAt);
            var cooldown = RemainingCooldown();
            if (remaining <= TimeSpan.Zero || cooldown > TimeSpan.Zero)
            {
                CompleteLocked(attempt, InstrumentPricePrecision.Unavailable,
                    cooldown > TimeSpan.Zero ? cooldown : FailureLifetime);
                return TimeSpan.Zero;
            }

            return remaining < RequestBudget ? remaining : RequestBudget;
        }
    }

    private async Task LoadAsync(Attempt attempt, TimeSpan budget, CancellationToken stoppingToken)
    {
        using var timeout = new CancellationTokenSource(budget, clock);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
        var category = attempt.Key.Category == MarketCategory.Linear ? Category.Linear : Category.Inverse;
        int? decimals = null;
        ExchangeFailureKind? failure = null;
        try
        {
            var response = await client.V5Api.ExchangeData.GetLinearInverseSymbolsAsync(
                category,
                symbol: attempt.Key.Symbol,
                ct: request.Token).ConfigureAwait(false);
            request.Token.ThrowIfCancellationRequested();

            if (response.Success)
            {
                decimals = BybitInstrumentPricePrecisionJson.Read(
                    response.OriginalData, response.Data, category, attempt.Key.Symbol);
                failure = decimals is null ? ExchangeFailureKind.InvalidResponse : null;
            }
            else
            {
                failure = BybitExchangeFailureMapper.Map(response.Error).Kind;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException)
        {
            failure = ExchangeFailureKind.Timeout;
        }
        catch (Exception)
        {
            failure = ExchangeFailureKind.Unknown;
        }

        lock (sync)
        {
            if (!IsCurrentLocked(attempt))
            {
                return;
            }

            if (clock.GetElapsedTime(attempt.StartedAt) >= AttemptBudget || timeout.IsCancellationRequested)
            {
                decimals = null;
                failure = ExchangeFailureKind.Timeout;
            }

            if (failure == ExchangeFailureKind.RateLimited)
            {
                rateLimitedAt = clock.GetTimestamp();
            }

            var precision = decimals is { } scale
                ? InstrumentPricePrecision.Available(scale)
                : InstrumentPricePrecision.Unavailable;
            var lifetime = failure == ExchangeFailureKind.RateLimited
                ? RateLimitCooldown
                : decimals is null ? FailureLifetime : PrecisionLifetime;
            CompleteLocked(attempt, precision, lifetime);
        }

        if (failure is { } failureKind)
        {
            LogUnavailable(logger, attempt.Key.Symbol, attempt.Key.Category, failureKind);
        }
    }

    private bool IsCurrentLocked(Attempt attempt) =>
        pending.TryGetValue(attempt.Key, out var current) && ReferenceEquals(attempt, current);

    private TimeSpan RemainingCooldown() =>
        rateLimitedAt is { } timestamp ? RateLimitCooldown - clock.GetElapsedTime(timestamp) : TimeSpan.Zero;

    private void CompleteLocked(Attempt attempt, InstrumentPricePrecision precision, TimeSpan lifetime)
    {
        if (results.Count >= Capacity)
        {
            results.Compact(0.1);
        }

        results.Set(attempt.Key, new CompletedAttempt(precision, clock.GetTimestamp(), lifetime),
            new MemoryCacheEntryOptions().SetSize(1));
        pending.Remove(attempt.Key);
    }

    [LoggerMessage(EventId = 1021, Level = LogLevel.Warning,
        Message = "Точность инструмента Bybit недоступна. Symbol={Symbol}, Category={Category}, FailureKind={FailureKind}")]
    private static partial void LogUnavailable(
        ILogger logger,
        string symbol,
        MarketCategory category,
        ExchangeFailureKind failureKind);

    private readonly record struct InstrumentKey(ExchangeId Exchange, MarketCategory Category, string Symbol);

    private sealed record Attempt(InstrumentKey Key, long StartedAt);

    private readonly record struct CompletedAttempt(
        InstrumentPricePrecision Precision,
        long RecordedAt,
        TimeSpan Lifetime);
}
