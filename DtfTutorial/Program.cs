using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using DtfTutorial;
using DurableTask.AzureStorage;
using DurableTask.Core;
using Microsoft.AspNetCore.Mvc;

#if DEBUG
// Direct Debug launches have no launch profile; explicit environment settings still take precedence.
using var hostSettings = new ConfigurationManager();
hostSettings
    .AddEnvironmentVariables("ASPNETCORE_")
    .AddEnvironmentVariables("DOTNET_")
    .AddCommandLine(args);
#endif

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
#if DEBUG
    EnvironmentName = hostSettings[HostDefaults.EnvironmentKey] ?? Environments.Development
#endif
});

var connectionString = builder.Configuration.GetConnectionString("DurableStorage");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Set ConnectionStrings:DurableStorage in appsettings.Development.json (Development only), dotnet user-secrets, or " +
        "the ConnectionStrings__DurableStorage environment variable. " +
        $"Environment: {builder.Environment.EnvironmentName}. " +
        $"Configuration directory: {builder.Environment.ContentRootPath}. See README.md.");
}

var taskHubName = builder.Configuration["DurableTask:TaskHubName"] ?? "DtfTutorialHub";
builder.Services.AddSingleton(new AzureStorageOrchestrationService(
    new AzureStorageOrchestrationServiceSettings
    {
        TaskHubName = taskHubName,
        MaxQueuePollingInterval = TimeSpan.FromSeconds(1),
        StorageAccountClientProvider = new StorageAccountClientProvider(connectionString)
    }));
builder.Services.AddSingleton<TaskHubClient>(services =>
    new TaskHubClient(services.GetRequiredService<AzureStorageOrchestrationService>()));
builder.Services.AddSingleton<TaskHubWorker>(services =>
{
    var worker = new TaskHubWorker(
        services.GetRequiredService<AzureStorageOrchestrationService>());
    worker.AddTaskOrchestrations(typeof(DemoOrchestration));
    worker.AddTaskActivities(
        new PrepareDemoActivity(services.GetRequiredService<ILogger<PrepareDemoActivity>>()),
        new ProcessDemoActivity(services.GetRequiredService<ILogger<ProcessDemoActivity>>()),
        new CompleteDemoActivity(services.GetRequiredService<ILogger<CompleteDemoActivity>>()));
    return worker;
});
builder.Services.AddHostedService<DurableTaskWorker>();
builder.Services.AddSingleton<OrchestrationRecovery>();
builder.Services.AddProblemDetails();
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();
app.UseExceptionHandler();
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "DTF Tutorial");
    options.RoutePrefix = string.Empty;
});

app.MapPost("/api/orchestrations", async (TaskHubClient client, ILogger<Program> logger) =>
{
    var instance = await client.CreateOrchestrationInstanceAsync(
        typeof(DemoOrchestration), string.Empty);
    logger.LogInformation("Started demo orchestration {InstanceId}", instance.InstanceId);
    return Results.Accepted(
        $"/api/orchestrations/status?instanceId={Uri.EscapeDataString(instance.InstanceId)}",
        new StartResponse(instance.InstanceId));
})
.WithName("StartDemo")
.WithSummary("Start the three-activity demo (about 21 seconds plus scheduling overhead).")
.Produces<StartResponse>(StatusCodes.Status202Accepted);

app.MapGet("/api/orchestrations/status", (
    [FromQuery] string instanceId, OrchestrationRecovery recovery,
    HttpContext context, CancellationToken cancellationToken) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return recovery.GetStatusAsync(instanceId, cancellationToken);
})
.WithName("GetDemoStatus")
.WithSummary("Get status, recreate failures, resume suspended work, and confirm worker pickup.")
.Produces<StatusResponse>()
.ProducesProblem(StatusCodes.Status404NotFound)
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status503ServiceUnavailable);

app.MapGet("/api/orchestrations/debug", async (
    [FromQuery] string instanceId, TaskHubClient client) =>
{
    if (string.IsNullOrWhiteSpace(instanceId))
    {
        return Results.Problem("instanceId must not be blank.", statusCode: 400);
    }

    var state = await client.GetOrchestrationStateAsync(instanceId);
    if (state is null)
    {
        return Results.NotFound(new { message = "Orchestration instance not found." });
    }

    var historyJson = await client.GetOrchestrationHistoryAsync(state.OrchestrationInstance);
    using var history = JsonDocument.Parse(historyJson);
    return Results.Ok(new DebugResponse(
        instanceId,
        state.OrchestrationInstance.ExecutionId,
        taskHubName,
        state.Name,
        DemoStatus.From(state.OrchestrationStatus),
        state.OrchestrationStatus.ToString(),
        state.CreatedTime,
        state.LastUpdatedTime,
        state.OrchestrationStatus is OrchestrationStatus.Completed or
            OrchestrationStatus.Failed or OrchestrationStatus.Canceled or
            OrchestrationStatus.Terminated ? state.CompletedTime : null,
        state.Input,
        state.Output,
        state.FailureDetails,
        history.RootElement.Clone()));
})
.WithName("GetDemoDebugDetails")
.WithSummary("Inspect DTF execution IDs, timestamps, output, failures, and persisted event history.")
.Produces<DebugResponse>()
.Produces(StatusCodes.Status404NotFound)
.ProducesProblem(StatusCodes.Status400BadRequest);

if (app.Environment.IsDevelopment() &&
    app.Configuration.GetValue<bool>("Tutorial:OpenBrowser"))
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var address = app.Urls.First();
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
        }
        catch (Win32Exception exception)
        {
            app.Logger.LogWarning(exception, "Could not open Swagger automatically. Browse to {Url}", address);
        }
    });
}

app.Run();
