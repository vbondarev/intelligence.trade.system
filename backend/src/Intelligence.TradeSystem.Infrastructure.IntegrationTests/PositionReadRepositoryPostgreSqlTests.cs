using Intelligence.TradeSystem.Application.Portfolio.Read;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Portfolio;
using Intelligence.TradeSystem.Domain.Snapshots;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using Xunit;

namespace Intelligence.TradeSystem.Infrastructure.IntegrationTests;

[Collection("PostgreSql-A")]
public sealed class PositionReadRepositoryPostgreSqlTests(PostgreSqlFixture fixture)
{
    private static readonly DateTimeOffset T0 =
        new(2026, 9, 20, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Display_entry_price_round_trips_through_Position_CAS_and_owned_detail()
    {
        var owner = CreateAccount(UserId.New());
        var position = CreatePosition(owner.Id, "BTCPERP", T0, settlementAsset: "USDC");
        await Persist(owner, [position]);

        await using var firstContext = fixture.CreateContext();
        var firstRepository = new PositionRepository(firstContext);
        var first = (await firstRepository.GetByIdAsync(owner.UserId, position.Id))!;
        Assert.Null(first.Value.DisplayEntryPrice);
        first.Value.ApplyObservation(
            size: 1m,
            observedAt: T0.AddSeconds(1),
            averageEntryPrice: 100m,
            positionValue: 100m,
            leverage: 2m,
            markPrice: 100m,
            unrealizedPnl: 0m,
            displayEntryPrice: 101.000000000000000123m);
        await firstRepository.SaveAsync(owner.UserId, first.Value, first.Version);

        await using var secondContext = fixture.CreateContext();
        var secondRepository = new PositionRepository(secondContext);
        var saved = (await secondRepository.GetByIdAsync(owner.UserId, position.Id))!;
        Assert.Equal(101.000000000000000123m, saved.Value.DisplayEntryPrice);
        Assert.Equal(100m, saved.Value.AverageEntryPrice);
        Assert.Single(saved.Value.Changes);
        var detailRepository = new PositionReadRepository(secondContext);
        var detail = (await detailRepository.GetByIdAsync(owner.UserId, position.Id))!;
        Assert.Equal(saved.Value.DisplayEntryPrice, detail.DisplayEntryPrice);
        Assert.Equal(100m, detail.ListItem.AverageEntryPrice);
        Assert.Null(await detailRepository.GetByIdAsync(UserId.New(), position.Id));

        await Assert.ThrowsAsync<Intelligence.TradeSystem.Application.Concurrency.ConcurrencyConflictException>(
            () => secondRepository.SaveAsync(owner.UserId, first.Value, first.Version));
        saved.Value.ApplyObservation(
            size: 1m,
            observedAt: T0.AddSeconds(2),
            averageEntryPrice: 100m,
            positionValue: 100m,
            leverage: 2m,
            markPrice: 100m,
            unrealizedPnl: 0m);
        await secondRepository.SaveAsync(owner.UserId, saved.Value, saved.Version);

        await using var thirdContext = fixture.CreateContext();
        var cleared = (await new PositionReadRepository(thirdContext).GetByIdAsync(owner.UserId, position.Id))!;
        Assert.Null(cleared.DisplayEntryPrice);
        Assert.Equal(100m, cleared.ListItem.AverageEntryPrice);
    }

    [Fact]
    public async Task Counts_use_one_query_for_every_position_state_of_one_owned_account_without_a_snapshot()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);
        var empty = CreateAccount(userId);
        var foreign = CreateAccount(UserId.New());
        var active = CreatePosition(account.Id, "ACTIVE", T0);
        var unknown = CreatePosition(account.Id, "UNKNOWN", T0);
        unknown.MarkUnknown(T0.AddMinutes(1));
        var stale = CreatePosition(account.Id, "STALE", T0);
        stale.RefreshFreshness(T0.AddMinutes(1), TimeSpan.Zero);
        var closed = CreatePosition(account.Id, "CLOSED", T0);
        closed.Close(T0.AddMinutes(1));
        var foreignPosition = CreatePosition(foreign.Id, "FOREIGN", T0);
        foreignPosition.Close(T0.AddMinutes(1));
        await Persist(account, [active, unknown, stale, closed]);
        await Persist(empty, []);
        await Persist(foreign, [foreignPosition]);

        var capture = new CommandCaptureInterceptor();
        await using var context = CreateCapturedContext(capture);
        var repository = new PositionReadRepository(context);

        Assert.Equal(new PositionReadCounts(3, 1), await repository.GetCountsByAccountAsync(userId, account.Id));
        var sql = Assert.Single(capture.Commands);
        Assert.Contains("count(", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("user_id", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exchange_account_id", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new PositionReadCounts(0, 0), await repository.GetCountsByAccountAsync(userId, empty.Id));
        Assert.Null(await repository.GetCountsByAccountAsync(userId, foreign.Id));
        Assert.Null(await repository.GetCountsByAccountAsync(userId, ExchangeAccountId.New()));
        Assert.Equal(new PositionReadCounts(0, 1), await repository.GetCountsByAccountAsync(foreign.UserId, foreign.Id));
    }

    [Fact]
    public async Task Market_valuation_inputs_are_user_scoped_unpaged_and_exclude_closed_positions()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);
        var foreign = CreateAccount(UserId.New());
        var positions = Enumerable.Range(0, 55)
            .Select(index => CreatePosition(
                account.Id,
                $"S{index}USDT",
                T0.AddSeconds(-index)))
            .ToArray();
        var closed = CreatePosition(account.Id, "CLOSEDUSDT", T0.AddMinutes(-2));
        closed.Close(T0.AddMinutes(-1));
        var foreignPosition = CreatePosition(foreign.Id, "FOREIGNUSDT", T0.AddMinutes(1));
        await Persist(account, [.. positions, closed]);
        await Persist(foreign, [foreignPosition]);

        var capture = new CommandCaptureInterceptor();
        await using var context = CreateCapturedContext(capture);
        var inputs = await new PositionReadRepository(context)
            .GetMarketValuationInputsByAccountAsync(userId, account.Id);

        Assert.Equal(positions.Length, inputs.Count);
        Assert.Equal(
            positions.Select(position => position.Id).OrderBy(id => id.Value),
            inputs.Select(input => input.Id).OrderBy(id => id.Value));
        Assert.All(inputs, input =>
        {
            Assert.Equal(ExchangeId.Bybit, input.ExchangeId);
            Assert.Equal(MarketCategory.Linear, input.MarketCategory);
            Assert.Equal(PositionTrackingState.Active, input.TrackingState);
        });
        Assert.Single(capture.Commands);
        Assert.Contains("user_id", capture.Commands[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exchange_account_id", capture.Commands[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("LIMIT", capture.Commands[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OFFSET", capture.Commands[0], StringComparison.OrdinalIgnoreCase);

        var repository = new PositionReadRepository(context);
        var foreignInputs = await repository.GetMarketValuationInputsByAccountAsync(userId, foreign.Id);
        Assert.Empty(foreignInputs);

        var ownerInputs = await repository.GetMarketValuationInputsByAccountAsync(foreign.UserId, foreign.Id);
        Assert.Equal(foreignPosition.Id, Assert.Single(ownerInputs).Id);
    }

    [Fact]
    public async Task List_is_user_scoped_and_applies_database_side_filters_and_cursor_order()
    {
        var owner = CreateAccount(UserId.New());
        var foreign = CreateAccount(UserId.New());
        var active = CreatePosition(owner.Id, "BTCUSDT", T0);
        var closed = CreatePosition(owner.Id, "CLOSEDUSDT", T0.AddMinutes(-1));
        closed.Close(T0.AddMinutes(1));
        var percentSymbol = CreatePosition(owner.Id, "A%B", T0.AddMinutes(-2));
        var percentWildcardCandidate = CreatePosition(owner.Id, "AXB", T0.AddMinutes(-3));
        var underscoreSymbol = CreatePosition(owner.Id, "A_B", T0.AddMinutes(-4));
        var underscoreWildcardCandidate = CreatePosition(owner.Id, "ACB", T0.AddMinutes(-5));
        var foreignPosition = CreatePosition(foreign.Id, "FOREIGN", T0.AddMinutes(1));

        await Persist(owner, [active, closed, percentSymbol, percentWildcardCandidate,
            underscoreSymbol, underscoreWildcardCandidate]);
        await Persist(foreign, [foreignPosition]);

        await using var context = fixture.CreateContext();
        var repository = new PositionReadRepository(context);

        var defaultPage = await repository.ListAsync(
            owner.UserId,
            PositionReadQuery.Create(null, null, null, null, 50, null));
        var defaultIds = defaultPage.Items.Select(item => item.Id).ToArray();

        Assert.Contains(active.Id, defaultIds);
        Assert.DoesNotContain(closed.Id, defaultIds);
        Assert.DoesNotContain(foreignPosition.Id, defaultIds);
        Assert.Empty((await repository.ListAsync(
            owner.UserId,
            PositionReadQuery.Create(foreign.Id, null, null, null, 50, null))).Items);
        Assert.Empty((await repository.ListAsync(
            owner.UserId,
            PositionReadQuery.Create(ExchangeAccountId.New(), null, null, null, 50, null))).Items);

        var closedPage = await repository.ListAsync(
            owner.UserId,
            PositionReadQuery.Create(null, PositionTrackingState.Closed, null, null, 50, null));
        Assert.Equal([closed.Id], closedPage.Items.Select(item => item.Id));

        var percentPage = await repository.ListAsync(
            owner.UserId,
            PositionReadQuery.Create(null, null, "a%b", null, 50, null));
        Assert.Equal([percentSymbol.Id], percentPage.Items.Select(item => item.Id));

        var underscorePage = await repository.ListAsync(
            owner.UserId,
            PositionReadQuery.Create(null, null, "a_b", null, 50, null));
        Assert.Equal([underscoreSymbol.Id], underscorePage.Items.Select(item => item.Id));

        var firstPage = await repository.ListAsync(
            owner.UserId,
            PositionReadQuery.Create(null, null, null, null, 2, null));
        Assert.Equal(2, firstPage.Items.Count);
        Assert.True(firstPage.HasMore);
        Assert.NotNull(firstPage.NextCursor);

        var secondPage = await repository.ListAsync(
            owner.UserId,
            PositionReadQuery.Create(null, null, null, null, 2, firstPage.NextCursor));
        Assert.Equal(
            firstPage.Items.Select(item => item.Id).Concat(secondPage.Items.Select(item => item.Id)).Distinct().ToArray(),
            firstPage.Items.Select(item => item.Id).Concat(secondPage.Items.Select(item => item.Id)).ToArray());
    }

    [Fact]
    public async Task List_query_shape_matches_the_three_approved_pagination_modes()
    {
        var userId = UserId.New();
        var accountA = CreateAccount(userId);
        var accountB = CreateAccount(userId);
        var positions = new[]
        {
            CreatePosition(accountA.Id, "BTCUSDT", T0),
            CreatePosition(accountA.Id, "ETHUSDT", T0.AddMinutes(-1)),
            CreatePosition(accountB.Id, "SOLUSDT", T0.AddMinutes(-2)),
        };
        await Persist(accountA, positions[..2]);
        await Persist(accountB, [positions[2]]);

        var capture = new CommandCaptureInterceptor();
        await using var context = CreateCapturedContext(capture);
        var repository = new PositionReadRepository(context);

        await repository.ListAsync(
            userId,
            PositionReadQuery.Create(null, null, null, null, 1, null));
        Assert.Single(capture.Commands);
        Assert.Contains("user_id", capture.Commands[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LIMIT", capture.Commands[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OFFSET", capture.Commands[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("position_changes", capture.Commands[0], StringComparison.OrdinalIgnoreCase);

        capture.Commands.Clear();
        var explicitFirst = await repository.ListAsync(
            userId,
            PositionReadQuery.Create(accountA.Id, null, null, null, 1, null));
        Assert.Single(capture.Commands);
        AssertPositionQuery(capture.Commands[0]);
        Assert.NotNull(explicitFirst.NextCursor);

        capture.Commands.Clear();
        await repository.ListAsync(
            userId,
            PositionReadQuery.Create(accountA.Id, null, null, null, 1, explicitFirst.NextCursor));
        Assert.Single(capture.Commands);
        AssertPositionQuery(capture.Commands[0]);

        capture.Commands.Clear();
        var multiFirst = await repository.ListAsync(
            userId,
            PositionReadQuery.Create(null, null, null, null, 1, null));
        capture.Commands.Clear();
        await repository.ListAsync(
            userId,
            PositionReadQuery.Create(null, null, null, null, 1, multiFirst.NextCursor));
        Assert.Equal(3, capture.Commands.Count);
        Assert.Contains(capture.Commands, command =>
            command.Contains("FROM exchange_accounts", StringComparison.OrdinalIgnoreCase) &&
            command.Contains("user_id", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(
            2,
            capture.Commands.Count(command =>
                command.Contains("FROM positions", StringComparison.OrdinalIgnoreCase)));
        Assert.All(
            capture.Commands.Where(command =>
                command.Contains("FROM positions", StringComparison.OrdinalIgnoreCase)),
            command => AssertPositionQuery(command));
    }

    [Fact]
    public async Task Single_account_continuation_uses_lookup_and_one_bounded_position_query()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);
        var positions = new[]
        {
            CreatePosition(account.Id, "BTCUSDT", T0),
            CreatePosition(account.Id, "ETHUSDT", T0.AddMinutes(-1)),
        };
        await Persist(account, positions);

        var capture = new CommandCaptureInterceptor();
        await using var context = CreateCapturedContext(capture);
        var repository = new PositionReadRepository(context);
        var first = await repository.ListAsync(
            userId,
            PositionReadQuery.Create(null, null, null, null, 1, null));

        capture.Commands.Clear();
        await repository.ListAsync(
            userId,
            PositionReadQuery.Create(null, null, null, null, 1, first.NextCursor));

        Assert.Equal(2, capture.Commands.Count);
        Assert.Contains(capture.Commands, command =>
            command.Contains("FROM exchange_accounts", StringComparison.OrdinalIgnoreCase) &&
            command.Contains("user_id", StringComparison.OrdinalIgnoreCase));
        var positionCommands = capture.Commands
            .Where(command => command.Contains("FROM positions", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Single(positionCommands);
        AssertPositionQuery(positionCommands[0]);
    }

    [Fact]
    public async Task List_composes_owned_account_symbol_side_and_tracking_state_filters()
    {
        var userId = UserId.New();
        var accountA = CreateAccount(userId);
        var accountB = CreateAccount(userId);
        var foreign = CreateAccount(UserId.New());
        var accountALong = CreatePosition(accountA.Id, "BTCUSDT", T0, PositionSide.Long);
        var accountAShort = CreatePosition(accountA.Id, "BTCUSDT", T0.AddMinutes(-1), PositionSide.Short);
        var accountBPosition = CreatePosition(accountB.Id, "BTCUSDT", T0, PositionSide.Long);
        var foreignPosition = CreatePosition(foreign.Id, "BTCUSDT", T0, PositionSide.Long);

        await Persist(accountA, [accountALong, accountAShort]);
        await Persist(accountB, [accountBPosition]);
        await Persist(foreign, [foreignPosition]);

        await using var context = fixture.CreateContext();
        var repository = new PositionReadRepository(context);

        var accountALongPage = await repository.ListAsync(
            userId,
            PositionReadQuery.Create(
                accountA.Id,
                PositionTrackingState.Active,
                "btcusdt",
                PositionSide.Long,
                50,
                null));
        var accountAShortPage = await repository.ListAsync(
            userId,
            PositionReadQuery.Create(
                accountA.Id,
                PositionTrackingState.Active,
                "BTCUSDT",
                PositionSide.Short,
                50,
                null));
        var accountBPage = await repository.ListAsync(
            userId,
            PositionReadQuery.Create(
                accountB.Id,
                null,
                null,
                null,
                50,
                null));

        Assert.Equal([accountALong.Id], accountALongPage.Items.Select(item => item.Id));
        Assert.Equal([accountAShort.Id], accountAShortPage.Items.Select(item => item.Id));
        Assert.Equal([accountBPosition.Id], accountBPage.Items.Select(item => item.Id));
        Assert.DoesNotContain(foreignPosition.Id, accountALongPage.Items.Select(item => item.Id));

        var firstMultiAccountPage = await repository.ListAsync(
            userId,
            PositionReadQuery.Create(null, null, null, null, 1, null));
        var secondMultiAccountPage = await repository.ListAsync(
            userId,
            PositionReadQuery.Create(
                null,
                null,
                null,
                null,
                1,
                firstMultiAccountPage.NextCursor));
        Assert.Equal(
            new[] { accountALong, accountBPosition }
                .OrderByDescending(position => position.FirstDetectedAt)
                .ThenByDescending(position => position.Id.Value)
                .Select(position => position.Id),
            firstMultiAccountPage.Items
                .Concat(secondMultiAccountPage.Items)
                .Select(item => item.Id));
    }

    [Fact]
    public async Task Cursor_traversal_returns_every_position_once_and_uses_id_desc_tie_breaker()
    {
        var owner = CreateAccount(UserId.New());
        var tiedPositions = Enumerable.Range(0, 4)
            .Select(index => CreatePosition(owner.Id, $"TIED{index}", T0))
            .ToArray();
        var positions = tiedPositions
            .Concat(
            [
                CreatePosition(owner.Id, "OLDER1", T0.AddMinutes(-1)),
                CreatePosition(owner.Id, "OLDER2", T0.AddMinutes(-2)),
            ])
            .ToArray();
        await Persist(owner, positions);

        var expected = positions
            .OrderByDescending(position => position.FirstDetectedAt)
            .ThenByDescending(position => position.Id.Value)
            .Select(position => position.Id)
            .ToArray();
        var actual = new List<PositionId>();
        PositionReadCursor? cursor = null;
        var hasMore = true;

        await using var context = fixture.CreateContext();
        var postgresOrder = await context.Database
            .SqlQueryRaw<Guid>(
                """
                SELECT p.position_id AS "Value"
                FROM positions AS p
                INNER JOIN exchange_accounts AS a
                    ON a.exchange_account_id = p.exchange_account_id
                WHERE a.user_id = {0}
                ORDER BY p.first_detected_at DESC, p.position_id DESC
                """,
                owner.UserId.Value)
            .ToArrayAsync();
        var repository = new PositionReadRepository(context);
        while (hasMore)
        {
            var page = await repository.ListAsync(
                owner.UserId,
                PositionReadQuery.Create(null, null, null, null, 2, cursor));
            actual.AddRange(page.Items.Select(item => item.Id));
            hasMore = page.HasMore;
            cursor = page.NextCursor;
        }

        Assert.Equal(expected, actual);
        Assert.Equal(expected.Select(id => id.Value), postgresOrder);
        Assert.Equal(expected.Length, actual.Distinct().Count());
        Assert.Equal(
            expected[..tiedPositions.Length],
            actual.Take(tiedPositions.Length).ToArray());
    }

    [Fact]
    public async Task Multi_account_continuation_uses_bounded_owned_account_queries_and_preserves_global_order()
    {
        var userId = UserId.New();
        ExchangeAccount[] accounts =
            [CreateAccount(userId), CreateAccount(userId), CreateAccount(userId)];
        var foreign = CreateAccount(UserId.New());
        var positions = accounts
            .SelectMany(account =>
                Enumerable.Range(0, 3)
                    .Select(index => CreatePosition(
                        account.Id,
                        index == 2 ? "ETHUSDT" : "BTCUSDT",
                        T0.AddMinutes(-index),
                        index == 1 ? PositionSide.Short : PositionSide.Long)))
            .ToArray();
        var closed = CreatePosition(accounts[0].Id, "CLOSED", T0.AddMinutes(-4));
        closed.Close(T0.AddMinutes(1));
        var foreignPosition = CreatePosition(foreign.Id, "FOREIGN", T0.AddMinutes(2));

        foreach (var account in accounts)
        {
            var accountPositions = positions.Where(position =>
                position.ExchangePositionKey.ExchangeAccountId == account.Id);
            await Persist(account, account == accounts[0]
                ? accountPositions.Append(closed).ToArray()
                : accountPositions.ToArray());
        }

        await Persist(foreign, [foreignPosition]);

        var expected = positions
            .OrderByDescending(position => position.FirstDetectedAt)
            .ThenByDescending(position => position.Id.Value)
            .Select(position => position.Id)
            .ToArray();

        var capture = new CommandCaptureInterceptor();
        await using var context = CreateCapturedContext(capture);
        var repository = new PositionReadRepository(context);
        var actual = new List<PositionId>();
        PositionReadCursor? cursor = null;
        PositionReadPage page;

        do
        {
            capture.Commands.Clear();
            page = await repository.ListAsync(
                userId,
                PositionReadQuery.Create(null, null, null, null, 1, cursor));
            actual.AddRange(page.Items.Select(item => item.Id));

            if (cursor is not null)
            {
                var positionCommands = capture.Commands
                    .Where(command => command.Contains("positions", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                Assert.Equal(accounts.Length, positionCommands.Length);
                Assert.All(positionCommands, command =>
                {
                    Assert.Contains("user_id", command, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("exchange_account_id", command, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("LIMIT", command, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("OFFSET", command, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("position_changes", command, StringComparison.OrdinalIgnoreCase);
                });
            }

            cursor = page.NextCursor;
        }
        while (page.HasMore);

        Assert.Equal(expected, actual);
        Assert.Equal(expected.Length, actual.Distinct().Count());
        Assert.DoesNotContain(foreignPosition.Id, actual);

        foreach (var pageSize in new[] { 50, 100 })
        {
            var first = await repository.ListAsync(
                userId,
                PositionReadQuery.Create(null, null, null, null, pageSize, null));
            var continuation = await repository.ListAsync(
                userId,
                PositionReadQuery.Create(null, null, null, null, pageSize, first.NextCursor));
            Assert.DoesNotContain(foreignPosition.Id, first.Items.Concat(continuation.Items)
                .Select(item => item.Id));
        }

        var filtered = await repository.ListAsync(
            userId,
            PositionReadQuery.Create(
                null,
                PositionTrackingState.Closed,
                "closed",
                PositionSide.Long,
                1,
                null));
        Assert.Equal([closed.Id], filtered.Items.Select(item => item.Id));

        var filteredFirstPage = await repository.ListAsync(
            userId,
            PositionReadQuery.Create(
                null,
                PositionTrackingState.Active,
                "btcusdt",
                PositionSide.Short,
                1,
                null));
        var filteredContinuation = await repository.ListAsync(
            userId,
            PositionReadQuery.Create(
                null,
                PositionTrackingState.Active,
                "btcusdt",
                PositionSide.Short,
                1,
                filteredFirstPage.NextCursor));
        Assert.All(
            filteredFirstPage.Items.Concat(filteredContinuation.Items),
            item => Assert.Equal(PositionSide.Short, item.Side));
    }

    [Fact]
    public async Task Detail_and_portfolio_reads_hide_foreign_resources_and_do_not_load_history_tables()
    {
        var owner = CreateAccount(UserId.New());
        var foreign = CreateAccount(UserId.New());
        var ownerPosition = CreatePosition(owner.Id, "BTCUSDT", T0);
        var foreignPosition = CreatePosition(foreign.Id, "ETHUSDT", T0);
        var portfolio = PortfolioState.Create(
            owner.Id,
            [ownerPosition],
            new PortfolioCapitalState(1000m, 800m, T0, 1000m),
            T0.AddMinutes(1),
            TimeSpan.FromMinutes(5));

        await Persist(owner, [ownerPosition], portfolio);
        await Persist(foreign, [foreignPosition]);

        await using var detailContext = fixture.CreateContext();
        var detailRepository = new PositionReadRepository(detailContext);
        Assert.NotNull(await detailRepository.GetByIdAsync(owner.UserId, ownerPosition.Id));
        Assert.Null(await detailRepository.GetByIdAsync(foreign.UserId, ownerPosition.Id));

        await using var portfolioContext = fixture.CreateContext();
        var portfolioRepository = new PortfolioReadRepository(
            portfolioContext,
            new FixedTimeProvider(T0.AddMinutes(2)));
        var summary = await portfolioRepository.GetLatestAsync(owner.UserId, owner.Id);
        var foreignSummary = await portfolioRepository.GetLatestAsync(foreign.UserId, owner.Id);
        var missingSummary = await portfolioRepository.GetLatestAsync(owner.UserId, ExchangeAccountId.New());

        Assert.True(summary.AccountExists);
        Assert.NotNull(summary.Summary);
        Assert.Equal(1000m, summary.Summary!.TotalEquity);
        Assert.False(foreignSummary.AccountExists);
        Assert.Null(foreignSummary.Summary);
        Assert.False(missingSummary.AccountExists);
    }

    [Fact]
    public async Task Portfolio_read_distinguishes_owned_without_snapshot_and_returns_latest_snapshot()
    {
        var withoutSnapshot = CreateAccount(UserId.New());
        await Persist(withoutSnapshot, []);

        var owner = CreateAccount(UserId.New());
        var position = CreatePosition(owner.Id, "BTCUSDT", T0);
        var older = PortfolioState.Create(
            owner.Id,
            [position],
            new PortfolioCapitalState(1000m, 800m, T0, 1000m),
            T0,
            TimeSpan.FromMinutes(5));
        var newer = PortfolioState.Create(
            owner.Id,
            [position],
            new PortfolioCapitalState(2000m, 1500m, T0.AddMinutes(1), 2000m),
            T0.AddMinutes(1),
            TimeSpan.FromMinutes(5));
        await Persist(owner, [position], older);

        await using (var context = fixture.CreateContext())
        {
            await new PortfolioStateRepository(context)
                .SaveAsync(owner.UserId, newer);
        }

        await using var readContext = fixture.CreateContext();
        var repository = new PortfolioReadRepository(readContext, new FixedTimeProvider(T0.AddMinutes(2)));
        var withoutSnapshotResult = await repository.GetLatestAsync(
            withoutSnapshot.UserId,
            withoutSnapshot.Id);
        var latestResult = await repository.GetLatestAsync(owner.UserId, owner.Id);

        Assert.True(withoutSnapshotResult.AccountExists);
        Assert.Null(withoutSnapshotResult.Summary);
        Assert.True(latestResult.AccountExists);
        Assert.NotNull(latestResult.Summary);
        Assert.Equal(2000m, latestResult.Summary!.TotalEquity);
        Assert.Equal(1500m, latestResult.Summary.AvailableCapital);
        Assert.Equal(T0.AddMinutes(1), latestResult.Summary.CalculatedAt);
    }

    [Fact]
    public async Task Read_queries_are_projection_only_and_have_inspectable_postgresql_plans()
    {
        var owner = CreateAccount(UserId.New());
        var position = CreatePosition(owner.Id, "A%B", T0);
        var portfolio = PortfolioState.Create(
            owner.Id,
            [position],
            new PortfolioCapitalState(1000m, 800m, T0, 1000m),
            T0.AddMinutes(1),
            TimeSpan.FromMinutes(5));
        await Persist(owner, [position], portfolio);

        var capture = new CommandCaptureInterceptor();
        await using var context = CreateCapturedContext(capture);
        var positionRepository = new PositionReadRepository(context);
        await positionRepository.ListAsync(
            owner.UserId,
            PositionReadQuery.Create(null, null, "a%b", null, 50, null));
        Assert.Contains(capture.Commands, command =>
            command.Contains("position_id", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(capture.Commands, command =>
            command.Contains("position_changes", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(capture.Commands, command =>
            command.Contains("lower", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(capture.Commands, command =>
            command.Contains("ILIKE", StringComparison.OrdinalIgnoreCase) ||
            command.Contains(" LIKE ", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(capture.Commands, command =>
            command.Contains("OFFSET", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(capture.Commands, command =>
            command.Contains("LIMIT", StringComparison.OrdinalIgnoreCase) &&
            command.Contains("first_detected_at", StringComparison.OrdinalIgnoreCase) &&
            command.Contains("position_id", StringComparison.OrdinalIgnoreCase));

        capture.Commands.Clear();
        var portfolioRepository = new PortfolioReadRepository(context, new FixedTimeProvider(T0.AddMinutes(2)));
        await portfolioRepository.GetLatestAsync(owner.UserId, owner.Id);
        Assert.Contains(capture.Commands, command =>
            command.Contains("portfolio_position_states", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(capture.Commands, command =>
            command.Contains("position_changes", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task List_and_detail_return_persisted_settlement_asset()
    {
        var owner = CreateAccount(UserId.New());
        var usdt = CreatePosition(owner.Id, "BTCUSDT", T0);
        var usdc = CreatePosition(owner.Id, "ETHUSDC", T0.AddMinutes(-1), settlementAsset: "USDC");
        await Persist(owner, [usdt, usdc]);

        await using var context = fixture.CreateContext();
        var repository = new PositionReadRepository(context);
        var page = await repository.ListAsync(
            owner.UserId,
            PositionReadQuery.Create(owner.Id, null, null, null, 50, null));
        var detail = await repository.GetByIdAsync(owner.UserId, usdc.Id);

        Assert.Equal(
            [SettlementAsset.From("USDT"), SettlementAsset.From("USDC")],
            page.Items.Select(item => item.SettlementAsset));
        Assert.NotNull(detail);
        Assert.Equal(SettlementAsset.From("USDC"), detail!.ListItem.SettlementAsset);
    }

    [Fact]
    public async Task Portfolio_read_returns_account_pnl_count_and_exposures_grouped_by_settlement_asset()
    {
        var owner = CreateAccount(UserId.New());
        var btcLong = CreatePosition(owner.Id, "BTCUSDT", T0, positionValue: 10000m, unrealizedPnl: 50m);
        var solShort = CreatePosition(
            owner.Id, "SOLUSDT", T0, PositionSide.Short, positionValue: 3000m, unrealizedPnl: -20m);
        var ethLong = CreatePosition(
            owner.Id, "ETHUSDC", T0, settlementAsset: "USDC", positionValue: 5000m, unrealizedPnl: 7m);
        var unknownValue = CreatePosition(
            owner.Id, "XRPUSDC", T0, PositionSide.Short, settlementAsset: "USDC", positionValue: null);
        var portfolio = PortfolioState.Create(
            owner.Id,
            [btcLong, solShort, ethLong, unknownValue],
            new PortfolioCapitalState(20000m, 15000m, T0, 19000m, accountUnrealizedPnl: -123.45m),
            T0.AddMinutes(1),
            TimeSpan.FromMinutes(5));
        await Persist(owner, [btcLong, solShort, ethLong, unknownValue], portfolio);

        await using var context = fixture.CreateContext();
        var result = await new PortfolioReadRepository(context, new FixedTimeProvider(T0.AddMinutes(2)))
            .GetLatestAsync(owner.UserId, owner.Id);

        var summary = Assert.IsType<PortfolioReadSummary>(result.Summary);
        Assert.Equal(-123.45m, summary.TotalUnrealizedPnl);
        Assert.Equal(4, summary.CurrentPositionCount);
        Assert.Equal(
            [
                new PortfolioExposureReadSummary(SettlementAsset.From("USDC"), null, 5000m, null),
                new PortfolioExposureReadSummary(SettlementAsset.From("USDT"), 13000m, 10000m, 3000m),
            ],
            summary.Exposures);
    }

    [Fact]
    public async Task Portfolio_read_evaluates_freshness_at_read_time()
    {
        var owner = CreateAccount(UserId.New());
        var position = CreatePosition(owner.Id, "BTCUSDT", T0);
        var portfolio = PortfolioState.Create(
            owner.Id,
            [position],
            new PortfolioCapitalState(1000m, 800m, T0, 1000m),
            T0.AddMinutes(1),
            TimeSpan.FromMinutes(5));
        Assert.True(portfolio.IsFresh);
        await Persist(owner, [position], portfolio);

        await using var freshContext = fixture.CreateContext();
        var fresh = await new PortfolioReadRepository(freshContext, new FixedTimeProvider(T0.AddMinutes(4)))
            .GetLatestAsync(owner.UserId, owner.Id);
        await using var staleContext = fixture.CreateContext();
        var stale = await new PortfolioReadRepository(staleContext, new FixedTimeProvider(T0.AddMinutes(30)))
            .GetLatestAsync(owner.UserId, owner.Id);

        Assert.True(fresh.Summary!.IsFresh);
        Assert.False(stale.Summary!.IsFresh);
    }

    private async Task Persist(
        ExchangeAccount account,
        IReadOnlyCollection<Position> positions,
        PortfolioState? portfolio = null)
    {
        await using var context = fixture.CreateContext();
        var accountRepository = new ExchangeAccountRepository(context);
        var positionRepository = new PositionRepository(context);
        await accountRepository.SaveAsync(account.UserId, account, null);
        foreach (var position in positions)
        {
            await positionRepository.SaveAsync(account.UserId, position, null);
        }

        if (portfolio is not null)
        {
            await new PortfolioStateRepository(context)
                .SaveAsync(account.UserId, portfolio);
        }
    }

    private TradeSystemDbContext CreateCapturedContext(
        CommandCaptureInterceptor capture)
    {
        var context = new TradeSystemDbContext(
            new DbContextOptionsBuilder<TradeSystemDbContext>()
                .UseNpgsql(
                    fixture.ConnectionString,
                    npgsqlOptions => npgsqlOptions.MigrationsAssembly(
                        typeof(TradeSystemDbContext).Assembly.GetName().Name))
                .AddInterceptors(capture)
                .Options);
        capture.Commands.Clear();
        return context;
    }

    private static void AssertPositionQuery(string command)
    {
        Assert.Contains("user_id", command, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exchange_account_id", command, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LIMIT", command, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OFFSET", command, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("position_changes", command, StringComparison.OrdinalIgnoreCase);
    }

    private static ExchangeAccount CreateAccount(UserId userId) =>
        ExchangeAccount.Create(
            ExchangeAccountId.New(),
            userId,
            ExchangeId.Bybit,
            ExchangeAccountProviderIdentity.From($"provider-{Guid.NewGuid():N}"),
            "Основной",
            ExchangeAccountConnectionStatus.Connected,
            ExchangeAccountCapabilities.ReadBalance | ExchangeAccountCapabilities.ReadPositions,
            T0);

    private static Position CreatePosition(
        ExchangeAccountId accountId,
        string symbol,
        DateTimeOffset firstDetectedAt,
        PositionSide positionSide = PositionSide.Long,
        string settlementAsset = "USDT",
        decimal? positionValue = 100m,
        decimal? unrealizedPnl = 0m) =>
        Position.Create(
            ExchangePositionKey.Create(
                accountId,
                InstrumentId.From(symbol),
                positionSide,
                0),
            MarketCategory.Linear,
            SettlementAsset.From(settlementAsset),
            1m,
            firstDetectedAt,
            firstDetectedAt,
            averageEntryPrice: 100m,
            positionValue: positionValue,
            leverage: 2m,
            markPrice: 100m,
            unrealizedPnl: unrealizedPnl);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class CommandCaptureInterceptor : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
