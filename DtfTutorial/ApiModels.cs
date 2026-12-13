using System.Text.Json;
using DurableTask.Core;

namespace DtfTutorial;

public sealed record StartResponse(string InstanceId);

public sealed record StatusResponse(
    string InstanceId,
    string Status,
    string OriginalInstanceId,
    string ExecutionId,
    string Action,
    bool? WorkerAcknowledged);

public sealed record DebugResponse(
    string InstanceId,
    string ExecutionId,
    string TaskHubName,
    string OrchestrationName,
    string Status,
    string RuntimeStatus,
    DateTime CreatedTime,
    DateTime LastUpdatedTime,
    DateTime? CompletedTime,
    string? Input,
    string? Output,
    FailureDetails? FailureDetails,
    JsonElement History);

public static class DemoStatus
{
    public static string From(OrchestrationStatus status) => status switch
    {
        OrchestrationStatus.Completed => "completed successfully",
        OrchestrationStatus.Failed or OrchestrationStatus.Canceled or
            OrchestrationStatus.Terminated => "failed",
        OrchestrationStatus.Pending or OrchestrationStatus.Running or
            OrchestrationStatus.ContinuedAsNew or OrchestrationStatus.Suspended => "in progress",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown DTF status.")
    };
}
