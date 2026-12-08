using Intelligence.TradeSystem.Api.Authentication;
using Intelligence.TradeSystem.Api.Errors;
using Intelligence.TradeSystem.Api.Operations;
using Intelligence.TradeSystem.Api.Realtime.V1;
using Intelligence.TradeSystem.Api.Services;
using Intelligence.TradeSystem.Api.Validation;
using Intelligence.TradeSystem.Application;
using Intelligence.TradeSystem.Exchanges;
using Intelligence.TradeSystem.Infrastructure;
using Intelligence.TradeSystem.Infrastructure.ApplicationEvents;
using Intelligence.TradeSystem.ServiceDefaults;

namespace Intelligence.TradeSystem.Api;

public partial class Program
{
    public static async Task Main(string[] args)
    {
        var isOutboxOperation = args is ["outbox-ops", ..];
        var operation = isOutboxOperation ? OutboxOperationsCommand.Parse(args[1..]) : null;
        if (isOutboxOperation && operation is null)
        {
            using var output = LoggerFactory.Create(logging => logging.AddJsonConsole());
            OutboxOperationsCommandLog.LogUsage(output.CreateLogger<OutboxOperationsCommand>());
            Environment.ExitCode = 2;
            return;
        }

        var builder = WebApplication.CreateBuilder(isOutboxOperation ? [] : args);

        builder.AddServiceDefaults();
        builder.Services.AddApplication();
        builder.Services.AddBybitExchange();
        builder.Services.AddInfrastructure(
            builder.Configuration,
            builder.Environment.ContentRootPath);
        builder.Services.AddPublicMarketSnapshotCaching(builder.Configuration);
        if (!builder.Environment.IsEnvironment("Testing"))
        {
            builder.Services.AddExchangeAccountBackgroundSynchronization(builder.Configuration);
            builder.Services.AddExchangeRealtimeObservation(builder.Configuration);
            builder.Services.AddApplicationEventOutboxDispatcher(builder.Configuration);
            builder.Services.AddPositionEvaluationScheduling(builder.Configuration);
        }

        builder.Services.AddApiPresentation();
        builder.Services.AddRealtimeV1();
        builder.Services.AddApiErrorHandling();
        builder.Services.AddApiOpenApi();
        builder.Services.AddApiValidation();
        builder.Services.AddCurrentUserContext();
        builder.Services.AddSnapshotHealthEvaluation(builder.Configuration);
        builder.Services.AddTradeAuthentication(builder.Configuration, builder.Environment);

        var app = builder.Build();
        if (operation is not null)
        {
            await RunOutboxOperationAsync(app, operation);
            return;
        }

        app.UseExceptionHandler();

        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI();
        }

        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/", () => Results.Ok(new
        {
            Service = "Intelligence.TradeSystem.Api",
            Status = "Started",
        }));
        app.MapControllers();
        app.MapHub<UpdatesHub>(
                "/hubs/v1/updates",
                options => options.CloseOnAuthenticationExpiration = true)
            .RequireAuthorization(TradeAuthorization.UserPolicy);
        app.MapDefaultEndpoints();

        await app.RunAsync();
    }

    private static async Task RunOutboxOperationAsync(WebApplication app, OutboxOperationsCommand operation)
    {
        await using var host = app;
        using var output = LoggerFactory.Create(logging => logging.AddJsonConsole());
        var logger = output.CreateLogger<OutboxOperationsCommand>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        await using var scope = app.Services.CreateAsyncScope();
        try
        {
            Environment.ExitCode = await operation.ExecuteAsync(
                scope.ServiceProvider.GetRequiredService<OutboxOperations>(), logger, timeout.Token);
        }
        catch (Exception exception)
        {
            OutboxOperationsCommandLog.LogFailure(logger, exception.GetType().Name);
            Environment.ExitCode = 1;
        }
    }
}
