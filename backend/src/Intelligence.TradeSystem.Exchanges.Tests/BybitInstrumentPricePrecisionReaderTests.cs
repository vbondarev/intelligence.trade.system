using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Bybit.Net.Clients;
using Bybit.Net.Enums;
using Bybit.Net.Interfaces.Clients;
using Bybit.Net.Interfaces.Clients.V5;
using Bybit.Net.Objects.Models.V5;
using Bybit.Net.Objects.Options;
using CryptoExchange.Net.Objects;
using Intelligence.TradeSystem.Application.Market.Positions;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Exchanges.Bybit.Public;
using Intelligence.TradeSystem.Exchanges.Tests.Realtime;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Intelligence.TradeSystem.Exchanges.Tests;

public sealed class BybitInstrumentPricePrecisionReaderTests
{
    [Theory]
    [InlineData("\"priceScale\":\"0\",", "\"tickSize\":\"1\"", 0)]
    [InlineData("\"priceScale\":0,", "\"tickSize\":1, \"maxPrice\":100", 0)]
    [InlineData("\"priceScale\":\"3\",", "\"tickSize\":\"0.0050\"", 3)]
    [InlineData("", "\"tickSize\":\"1\"", null)]
    [InlineData("\"priceScale\":\"-1\",", "\"tickSize\":\"1\"", null)]
    [InlineData("\"priceScale\":\"29\",", "\"tickSize\":\"1\"", null)]
    [InlineData("\"priceScale\":\"2\",", "\"tickSize\":\"0.001\"", null)]
    [InlineData("\"priceScale\":\"2\",", "\"tickSize\":\"0.010000000000000000000000000001\"", null)]
    [InlineData("\"priceScale\":\"2\",", "", null)]
    public async Task Sdk_payload_checks_presence_and_value_of_both_metadata_fields(
        string scale, string tickSize, int? expected)
    {
        using var handler = new ResponseHandler(ResponseJson("inverse", "BTCUSD", scale, tickSize));
        using var http = new HttpClient(handler);
        using var reader = CreateReader(http);
        await reader.StartAsync(CancellationToken.None);

        Assert.Equal(InstrumentPricePrecision.Pending, Read(reader, "btcusd", MarketCategory.Inverse));
        var loaded = await WaitForResultAsync(reader, "BTCUSD", MarketCategory.Inverse);

        Assert.Equal(expected, loaded.Decimals);
        Assert.Equal(1, handler.Calls);
        Assert.Contains("category=inverse", handler.LastRequest?.Query);
        Assert.Contains("symbol=BTCUSD", handler.LastRequest?.Query);
        await reader.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Running_and_queued_keys_are_bounded_and_share_results()
    {
        var calls = new ConcurrentQueue<(Category Category, string Symbol)>();
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bothRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<HttpResult<BybitResponse<BybitLinearInverseSymbol>>> Load(
            Category category, string symbol, CancellationToken token)
        {
            calls.Enqueue((category, symbol));
            if (calls.Count == 2)
            {
                bothRunning.TrySetResult();
            }

            await releaseFirst.Task.WaitAsync(token);
            return ValidResult(category, symbol);
        }

        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        using var reader = CreateReader(Load, clock);
        await reader.StartAsync(CancellationToken.None);
        Assert.True(Read(reader, "XRPUSDT").IsPending);
        Assert.True(Read(reader, "XRPUSDT", MarketCategory.Inverse).IsPending);
        await bothRunning.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 30)
            .Select(_ => Task.Run(() => Read(reader, " xrpusdt "))));
        Assert.All(concurrent, result => Assert.True(result.IsPending));
        Assert.True(Read(reader, "BTCUSDT").IsPending);
        Assert.True(Read(reader, "ETHUSDT").IsPending);
        Assert.Equal(InstrumentPricePrecision.Unavailable, Read(reader, "SOLUSDT"));
        Assert.Equal(InstrumentPricePrecision.Unavailable, Read(reader, "XRPUSDT", MarketCategory.Spot));
        Assert.Equal(2, calls.Count);

        releaseFirst.SetResult();
        foreach (var key in new[]
        {
            ("XRPUSDT", MarketCategory.Linear), ("XRPUSDT", MarketCategory.Inverse),
            ("BTCUSDT", MarketCategory.Linear), ("ETHUSDT", MarketCategory.Linear),
        })
        {
            Assert.Equal(3, (await WaitForResultAsync(reader, key.Item1, key.Item2)).Decimals);
        }
        Assert.Equal(4, calls.Count);
        Assert.Equal(3, Read(reader, "XRPUSDT").Decimals);
        Assert.Equal(4, calls.Count);

        clock.Advance(TimeSpan.FromHours(1));
        Assert.True(Read(reader, "XRPUSDT").IsPending);
        Assert.Equal(3, (await WaitForResultAsync(reader, "XRPUSDT")).Decimals);
        Assert.Equal(5, calls.Count);
        await reader.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Expired_queued_attempt_is_terminal_and_late_running_response_cannot_publish()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new ConcurrentQueue<string>();
        async Task<HttpResult<BybitResponse<BybitLinearInverseSymbol>>> Load(
            Category category, string symbol, CancellationToken _)
        {
            calls.Enqueue(symbol);
            if (calls.Count == 2)
            {
                entered.TrySetResult();
            }

            await release.Task;
            return ValidResult(category, symbol);
        }

        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        using var reader = CreateReader(Load, clock);
        await reader.StartAsync(CancellationToken.None);
        Assert.True(Read(reader, "BTCUSDT").IsPending);
        Assert.True(Read(reader, "ETHUSDT").IsPending);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(Read(reader, "XRPUSDT").IsPending);
        clock.Advance(TimeSpan.FromSeconds(8));
        Assert.Equal(InstrumentPricePrecision.Unavailable, Read(reader, "XRPUSDT"));
        Assert.Equal(InstrumentPricePrecision.Unavailable, Read(reader, "BTCUSDT"));

        release.SetResult();
        await reader.StopAsync(CancellationToken.None);

        Assert.Equal(2, calls.Count);
        Assert.Equal(InstrumentPricePrecision.Unavailable, Read(reader, "BTCUSDT"));
    }

    [Fact]
    public async Task Rate_limited_attempt_prevents_new_loads_until_cooldown_expires()
    {
        const string rateLimit = """{"retCode":10006,"retMsg":"Too many visits","result":{},"retExtInfo":{},"time":1710000000000}""";
        using var handler = new ResponseHandler(rateLimit);
        using var http = new HttpClient(handler);
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        using var reader = CreateReader(http, clock);
        await reader.StartAsync(CancellationToken.None);
        Assert.True(Read(reader, "BTCUSDT").IsPending);
        Assert.Equal(InstrumentPricePrecision.Unavailable, await WaitForResultAsync(reader, "BTCUSDT"));

        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(InstrumentPricePrecision.Unavailable, Read(reader, "ETHUSDT"));
        Assert.Equal(1, handler.Calls);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(Read(reader, "ETHUSDT").IsPending);
        Assert.Equal(InstrumentPricePrecision.Unavailable, await WaitForResultAsync(reader, "ETHUSDT"));
        Assert.Equal(2, handler.Calls);
        await reader.StopAsync(CancellationToken.None);
    }

    private static InstrumentPricePrecision Read(
        BybitInstrumentPricePrecisionReader reader, string symbol, MarketCategory category = MarketCategory.Linear) =>
        reader.Read(ExchangeId.Bybit, category, symbol);

    private static async Task<InstrumentPricePrecision> WaitForResultAsync(
        BybitInstrumentPricePrecisionReader reader, string symbol, MarketCategory category = MarketCategory.Linear)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var result = Read(reader, symbol, category);
            if (!result.IsPending)
            {
                return result;
            }

            await Task.Delay(10, timeout.Token);
        }
    }

    private static BybitInstrumentPricePrecisionReader CreateReader(HttpClient http, TimeProvider? clock = null)
    {
        var client = new BybitRestClient(http, NullLoggerFactory.Instance, Options.Create(new BybitRestOptions
        {
            OutputOriginalData = true,
            RateLimitingBehaviour = RateLimitingBehaviour.Fail,
        }));
        return new(client, clock ?? TimeProvider.System, NullLogger<BybitInstrumentPricePrecisionReader>.Instance);
    }

    private static BybitInstrumentPricePrecisionReader CreateReader(
        Func<Category, string, CancellationToken, Task<HttpResult<BybitResponse<BybitLinearInverseSymbol>>>> load,
        TimeProvider clock)
    {
        var exchangeData = new Mock<IBybitRestClientApiExchangeData>();
        exchangeData
            .Setup(data => data.GetLinearInverseSymbolsAsync(
                It.IsAny<Category>(), It.IsAny<string>(), null, null, null, null, null, It.IsAny<CancellationToken>()))
            .Returns((Category category, string symbol, string? _, SymbolStatus? _, SymbolType? _, int? _,
                string? _, CancellationToken token) => load(category, symbol, token));
        var v5 = new Mock<IBybitRestClientApi>();
        v5.SetupGet(api => api.ExchangeData).Returns(exchangeData.Object);
        var client = new Mock<IBybitRestClient>();
        client.SetupGet(api => api.V5Api).Returns(v5.Object);
        return new(client.Object, clock, NullLogger<BybitInstrumentPricePrecisionReader>.Instance);
    }

    private static HttpResult<BybitResponse<BybitLinearInverseSymbol>> ValidResult(Category category, string symbol) =>
        new("Bybit", new BybitResponse<BybitLinearInverseSymbol>
        {
            Category = category,
            List =
            [
                new BybitLinearInverseSymbol
                {
                    Name = symbol,
                    PriceScale = 3,
                    PriceFilter = new BybitLinearInversePriceFilter { TickSize = 0.001m },
                },
            ],
        }, null!)
        {
            OriginalData = ResponseJson(category == Category.Linear ? "linear" : "inverse", symbol,
                "\"priceScale\":\"3\",", "\"tickSize\":\"0.001\""),
        };

    private static string ResponseJson(string category, string symbol, string scale, string tickSize) => $$$"""
        {"retCode":0,"retMsg":"OK","result":{"category":"{{{category}}}","list":[{"symbol":"{{{symbol}}}",
        {{{scale}}} "priceFilter":{ {{{tickSize}}} }}]},"retExtInfo":{},"time":1710000000000}
        """;

    private sealed class ResponseHandler(string payload) : HttpMessageHandler
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public Uri? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request.RequestUri;
            Interlocked.Increment(ref calls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                RequestMessage = request,
            });
        }
    }
}
