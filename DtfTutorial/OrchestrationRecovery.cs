using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DurableTask.Core;
using DurableTask.Core.Exceptions;
using Newtonsoft.Json.Linq;

namespace DtfTutorial;

public sealed class OrchestrationRecovery(
    TaskHubClient client,
    ILogger<OrchestrationRecovery> logger)
{
    public async Task<IResult> GetStatusAsync(
        string? instanceId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return Results.Problem("instanceId must not be blank.", statusCode: 400);
        }

        var state = await client.GetOrchestrationStateAsync(instanceId).WaitAsync(cancellationToken);
        if (state is null)
        {
            return Results.Problem("Orchestration instance not found.", statusCode: 404);
        }

        var effectiveId = instanceId;
        var action = "none";
        if (state.OrchestrationStatus == OrchestrationStatus.Failed)
        {
            // One durable replacement ID per failed execution prevents duplicate polling/retry starts.
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(
                $"{state.OrchestrationInstance.InstanceId}:{state.OrchestrationInstance.ExecutionId}"));
            effectiveId = "recovery-" + Convert.ToHexStringLower(hash);
            var replacement = await client.GetOrchestrationStateAsync(effectiveId)
                .WaitAsync(cancellationToken);
            action = "existing replacement";
            if (replacement is null)
            {
                // Persisted input is already JSON; do not encode it a second time.
                var input = state.Input is null ? null : JToken.Parse(state.Input);
                try
                {
                    await client.CreateOrchestrationInstanceAsync(
                        state.Name, state.Version, effectiveId, input, state.Tags,
                        Enum.GetValues<OrchestrationStatus>()).WaitAsync(cancellationToken);
                    action = "recreated";
                    logger.LogInformation("Recreated failed orchestration {OriginalInstanceId} as {InstanceId}",
                        instanceId, effectiveId);
                }
                catch (OrchestrationAlreadyExistsException exception)
                {
                    logger.LogInformation(exception,
                        "Another request already created replacement {InstanceId}", effectiveId);
                }
            }
            state = replacement;
        }

        if (state?.OrchestrationStatus == OrchestrationStatus.Suspended)
        {
            await client.ResumeInstanceAsync(state.OrchestrationInstance,
                "Resume requested by the tutorial status GET.").WaitAsync(cancellationToken);
            action = "resumed";
            logger.LogInformation("Requested resume of orchestration {InstanceId}", effectiveId);
        }

        if (state is not null && IsTerminal(state.OrchestrationStatus))
        {
            return Status(instanceId, state, action, workerAcknowledged: null);
        }

        return await ConfirmWorkerAsync(instanceId, effectiveId, action, cancellationToken);
    }

    private async Task<IResult> ConfirmWorkerAsync(
        string originalId, string effectiveId, string action, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var eventName = $"TutorialStatusCheck-{Guid.NewGuid():N}";
        try
        {
            // The demo ignores this event. Its persisted history entry proves a worker processed this GET.
            await client.RaiseEventAsync(new OrchestrationInstance { InstanceId = effectiveId },
                eventName, string.Empty).WaitAsync(timeout.Token);

            while (true)
            {
                var state = await client.GetOrchestrationStateAsync(effectiveId).WaitAsync(timeout.Token);
                if (state is not null)
                {
                    if (IsTerminal(state.OrchestrationStatus))
                    {
                        return Status(originalId, state, action, workerAcknowledged: null);
                    }

                    var historyJson = await client.GetOrchestrationHistoryAsync(state.OrchestrationInstance)
                        .WaitAsync(timeout.Token);
                    using var history = JsonDocument.Parse(historyJson);
                    if (history.RootElement.EnumerateArray().Any(entry =>
                        entry.TryGetProperty("Name", out var name) && name.GetString() == eventName))
                    {
                        logger.LogInformation("Worker acknowledged status check for {InstanceId}", effectiveId);
                        return Status(originalId, state, action, workerAcknowledged: true);
                    }
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), timeout.Token);
            }
        }
        catch (OperationCanceledException) when (
            timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Worker did not acknowledge status check for {InstanceId} within 10 seconds",
                effectiveId);
            return Results.Problem(
                "No worker acknowledgement within 10 seconds. Work may still be queued; " +
                "check worker logs, Azure connectivity, and task hub leases before retrying.",
                statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object?>
                {
                    ["instanceId"] = effectiveId,
                    ["originalInstanceId"] = originalId,
                    ["action"] = action,
                    ["workerAcknowledged"] = false,
                    ["statusUrl"] = $"/api/orchestrations/status?instanceId={Uri.EscapeDataString(effectiveId)}"
                });
        }
    }

    private static bool IsTerminal(OrchestrationStatus status) => status is
        OrchestrationStatus.Completed or OrchestrationStatus.Failed or
        OrchestrationStatus.Canceled or OrchestrationStatus.Terminated;

    private static IResult Status(
        string originalId, OrchestrationState state, string action, bool? workerAcknowledged) =>
        Results.Ok(new StatusResponse(
            state.OrchestrationInstance.InstanceId,
            DemoStatus.From(state.OrchestrationStatus),
            originalId,
            state.OrchestrationInstance.ExecutionId,
            action,
            workerAcknowledged));
}
