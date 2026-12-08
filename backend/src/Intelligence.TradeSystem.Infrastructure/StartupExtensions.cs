using Intelligence.TradeSystem.Application.Accounts.Credentials;
using Intelligence.TradeSystem.Application.Accounts;
using Intelligence.TradeSystem.Application.Assessments;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Portfolio;
using Intelligence.TradeSystem.Application.Portfolio.Read;
using Intelligence.TradeSystem.Application.Portfolio.Timeline;
using Intelligence.TradeSystem.Application.Realtime;
using Intelligence.TradeSystem.Application.Recommendations;
using Intelligence.TradeSystem.Infrastructure.ApplicationEvents;
using Intelligence.TradeSystem.Infrastructure.BackgroundSynchronization;
using Intelligence.TradeSystem.Infrastructure.Evaluation;
using Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;
using Intelligence.TradeSystem.Infrastructure.MarketCaching;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;
using Intelligence.TradeSystem.Infrastructure.RecommendationPolicy;
using Intelligence.TradeSystem.Infrastructure.Realtime;
using Intelligence.TradeSystem.Infrastructure.Security;
using Intelligence.TradeSystem.Application.Market;
using Intelligence.TradeSystem.Application.Market.Positions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Intelligence.TradeSystem.Infrastructure;

public static class StartupExtensions
{
    private const string ConnectionStringName = "TradeSystem";

    public static IServiceCollection AddPublicMarketSnapshotCaching(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton<
            IValidateOptions<PublicMarketSnapshotCacheOptions>,
            PublicMarketSnapshotCacheOptionsValidator>();
        services
            .AddOptions<PublicMarketSnapshotCacheOptions>()
            .Bind(configuration.GetSection(PublicMarketSnapshotCacheOptions.SectionName))
            .ValidateOnStart();
        services.AddHybridCache();
        services.AddSingleton<IPublicMarketSnapshotCache, PublicMarketSnapshotCache>();
        services.RemoveAll<IMarketSnapshotService>();
        services.AddScoped<IMarketSnapshotService, CachedMarketSnapshotService>();

        return services;
    }

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        string? contentRootPath = null)
    {
        RegisterRecommendationPolicy(services, configuration, contentRootPath);
        RegisterPositionEvaluationPolicy(services, configuration);

        var connectionString = GetRequiredConnectionString(configuration);

        var credentialProtection = ReadCredentialProtectionOptions(configuration);
        var keyRing = CredentialKeyRing.Create(credentialProtection);

        services.AddDbContext<TradeSystemDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsqlOptions => npgsqlOptions.MigrationsAssembly(
                    typeof(TradeSystemDbContext).Assembly.GetName().Name)));

        services.TryAddSingleton<RealtimeObservationReadOptions>(_ =>
        {
            var observationOptions = configuration
                .GetSection(ExchangeRealtimeObservationOptions.SectionName)
                .Get<ExchangeRealtimeObservationOptions>()
                ?? new ExchangeRealtimeObservationOptions();
            return new RealtimeObservationReadOptions
            {
                HeartbeatStaleAfter = observationOptions.HeartbeatStaleAfter,
            };
        });

        services.AddSingleton(keyRing);
        services.AddSingleton<IExchangeCredentialProtector, AesGcmExchangeCredentialProtector>();
        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services
            .AddHealthChecks()
            .AddDbContextCheck<TradeSystemDbContext>("postgresql");
        services.AddScoped<IExchangeAccountRepository, ExchangeAccountRepository>();
        services.AddScoped<IExchangeAccountSyncCandidateSource, ExchangeAccountSyncCandidateSource>();
        services.AddScoped<IExchangeAccountCredentialStore, ExchangeAccountCredentialStore>();
        services.AddScoped<IExchangeAccountSyncTransaction, ExchangeAccountSyncTransaction>();
        services.AddScoped<IExchangeAccountLifecycleTransaction, ExchangeAccountLifecycleTransaction>();
        services.AddScoped<IPositionEvaluationTransaction, PositionEvaluationTransaction>();
        services.AddScoped<IPositionRepository, PositionRepository>();
        services.AddScoped<IPositionReadStore, PositionReadRepository>();
        services.AddScoped<IPositionTimelineReadStore, PositionTimelineReadRepository>();
        services.AddScoped<IPositionMarketIdentityStore, PositionMarketIdentityRepository>();
        services.AddScoped<IRealtimeObservationStateStore, RealtimeObservationStateStore>();
        services.AddScoped<IPositionObservationCursorStore, PositionObservationCursorStore>();
        services.AddScoped<IExchangeRestOrderingEvidenceStore, ExchangeRestOrderingEvidenceStore>();
        services.AddScoped<IWalletObservationCursorStore, WalletObservationCursorStore>();
        services.AddScoped<IMarketMarkPriceStore, MarketMarkPriceStore>();
        services.AddScoped<PositionReadService>();
        services.AddScoped<PositionTimelineService>();
        services.AddScoped<ApplicationEventOutbox>();
        services.AddScoped<OutboxOperations>();
        services.AddScoped<IApplicationEventOutbox>(
            serviceProvider => serviceProvider.GetRequiredService<ApplicationEventOutbox>());
        services.AddScoped<IOutboxMessageStore>(
            serviceProvider => serviceProvider.GetRequiredService<ApplicationEventOutbox>());
        services.AddScoped<IPortfolioStateRepository, PortfolioStateRepository>();
        services.AddScoped<IPortfolioReadStore, PortfolioReadRepository>();
        services.AddScoped<PortfolioReadService>();
        services.AddScoped<IPositionAssessmentRepository, PositionAssessmentRepository>();
        services.AddScoped<IPositionAssessmentComparisonStore, PositionAssessmentComparisonStore>();
        if (services.Any(descriptor =>
                descriptor.ServiceType == typeof(IMarketSnapshotService)))
        {
            services.AddScoped<PositionEvaluationService>();
        }
        services.AddScoped<RecommendationRepository>();
        services.AddScoped<IRecommendationRepository>(
            serviceProvider => serviceProvider.GetRequiredService<RecommendationRepository>());
        services.AddScoped<RecommendationStabilityStateRepository>();
        services.AddScoped<IRecommendationStabilityStateRepository>(
            serviceProvider => serviceProvider.GetRequiredService<RecommendationStabilityStateRepository>());
        services.AddScoped<IRecommendationPublicationTransaction, RecommendationPublicationTransaction>();
        services.AddScoped<RecommendationService>();

        return services;
    }

    private static void RegisterPositionEvaluationPolicy(
        IServiceCollection services,
        IConfiguration configuration)
    {
        var section = configuration.GetSection(PositionEvaluationPolicyOptions.SectionName);
        if (!section.Exists())
        {
            throw new InvalidOperationException(
                "PositionEvaluationPolicy configuration is required.");
        }

        var options = section.Get<PositionEvaluationPolicyOptions>()
            ?? throw new InvalidOperationException(
                "PositionEvaluationPolicy configuration is invalid.");
        services.AddSingleton(options.ToDomain());
    }

    private static void RegisterRecommendationPolicy(
        IServiceCollection services,
        IConfiguration configuration,
        string? contentRootPath)
    {
        var path = configuration
            .GetSection(RecommendationPolicyOptions.SectionName)["Path"];
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException(
                "RecommendationPolicy:Path configuration is required.");

        services.AddSingleton<IRecommendationPolicyDefinitionProvider>(
            new JsonRecommendationPolicyDefinitionProvider(path, contentRootPath));
    }

    public static IServiceCollection AddExchangeAccountBackgroundSynchronization(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton<
            IValidateOptions<ExchangeAccountBackgroundSyncOptions>,
            ExchangeAccountBackgroundSyncOptionsValidator>();
        services
            .AddOptions<ExchangeAccountBackgroundSyncOptions>()
            .Bind(configuration.GetSection(ExchangeAccountBackgroundSyncOptions.SectionName))
            .ValidateOnStart();

        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);

        services.AddSingleton<IExchangeAccountBackgroundSyncSweep, ExchangeAccountBackgroundSyncSweep>();
        services.AddHostedService<ExchangeAccountBackgroundSyncWorker>();
        return services;
    }

    public static IServiceCollection AddExchangeRealtimeObservation(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton<
            IValidateOptions<ExchangeRealtimeObservationOptions>,
            ExchangeRealtimeObservationOptionsValidator>();
        services
            .AddOptions<ExchangeRealtimeObservationOptions>()
            .Bind(configuration.GetSection(ExchangeRealtimeObservationOptions.SectionName))
            .ValidateOnStart();
        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services.Replace(ServiceDescriptor.Singleton<ExchangeAccountObservationCoordinator>(
            serviceProvider => new ExchangeAccountObservationCoordinator(
                serviceProvider.GetRequiredService<IServiceScopeFactory>(),
                serviceProvider.GetRequiredService<TimeProvider>(),
                serviceProvider
                    .GetRequiredService<IOptions<ExchangeRealtimeObservationOptions>>()
                    .Value
                    .QueueCapacity)));
        services.Replace(ServiceDescriptor.Singleton<IExchangeAccountSyncService>(
            serviceProvider => serviceProvider.GetRequiredService<ExchangeAccountObservationCoordinator>()));
        services.AddSingleton<ExchangeRealtimeObservationSupervisor>();
        services.AddHostedService<ExchangeRealtimeObservationWorker>();
        services.AddHostedService<MarketPriceSubscriptionCoordinator>();
        return services;
    }

    public static IServiceCollection AddPositionEvaluationScheduling(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services.TryAddSingleton<PositionEvaluationScheduleClock>();
        services.TryAddScoped<PositionEvaluationScheduleStore>();
        services.TryAddScoped<PositionEvaluationScheduleExecutor>();
        services.TryAddScoped<PositionEvaluationSignalStore>();
        services.TryAddScoped<PositionEvaluationSignalHandler>();
        services.AddScoped<IApplicationEventHandler<PositionOpenedEventV1>>(p => p.GetRequiredService<PositionEvaluationSignalHandler>());
        services.AddScoped<IApplicationEventHandler<PositionChangedEventV1>>(p => p.GetRequiredService<PositionEvaluationSignalHandler>());
        services.AddScoped<IApplicationEventHandler<PortfolioUpdatedEventV1>>(p => p.GetRequiredService<PositionEvaluationSignalHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<
            IValidateOptions<PositionEvaluationScheduleOptions>, PositionEvaluationScheduleOptionsValidator>());
        services.AddOptions<PositionEvaluationScheduleOptions>()
            .Bind(configuration.GetSection(PositionEvaluationScheduleOptions.SectionName))
            .ValidateOnStart();
        services.AddHostedService<PositionEvaluationScheduleWorker>();
        return services;
    }

    public static IServiceCollection AddApplicationEventOutboxDispatcher(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services
            .AddSingleton<IValidateOptions<ApplicationEventOutboxDispatcherOptions>,
                ApplicationEventOutboxDispatcherOptionsValidator>();
        services
            .AddOptions<ApplicationEventOutboxDispatcherOptions>()
            .Bind(configuration.GetSection(ApplicationEventOutboxDispatcherOptions.SectionName))
            .ValidateOnStart();

        services.AddHostedService<ApplicationEventOutboxDispatcherWorker>();
        return services;
    }

    private static string GetRequiredConnectionString(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"ConnectionStrings:{ConnectionStringName} configuration is required.");
        }

        try
        {
            _ = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            // Исключение parser не переносится в цепочку: вложенные ошибки преобразования
            // могут содержать исходное значение connection string вместе с secrets.
            throw new InvalidOperationException(
                $"ConnectionStrings:{ConnectionStringName} configuration is malformed.");
        }

        return connectionString;
    }

    private static CredentialProtectionOptions ReadCredentialProtectionOptions(
        IConfiguration configuration)
    {
        var section = configuration.GetSection(CredentialProtectionOptions.SectionName);
        var keys = section
            .GetSection("Keys")
            .GetChildren()
            .ToDictionary(
                child => child.Key,
                child => child.Value ?? string.Empty,
                StringComparer.Ordinal);

        return new CredentialProtectionOptions
        {
            ActiveKeyId = section["ActiveKeyId"],
            Keys = keys,
        };
    }
}
