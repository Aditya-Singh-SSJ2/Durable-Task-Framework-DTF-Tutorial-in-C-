using System.Diagnostics;
using DtfTutorial;
using DurableTask.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace DtfTutorial.Tests;

public sealed class DemoTests
{
    [Theory]
    [InlineData(OrchestrationStatus.Completed, "completed successfully")]
    [InlineData(OrchestrationStatus.Pending, "in progress")]
    [InlineData(OrchestrationStatus.Running, "in progress")]
    [InlineData(OrchestrationStatus.ContinuedAsNew, "in progress")]
    [InlineData(OrchestrationStatus.Suspended, "in progress")]
    [InlineData(OrchestrationStatus.Failed, "failed")]
    [InlineData(OrchestrationStatus.Canceled, "failed")]
    [InlineData(OrchestrationStatus.Terminated, "failed")]
    public void MapsDtfStatusToMinimalApiStatus(OrchestrationStatus status, string expected)
    {
        Assert.Equal(expected, DemoStatus.From(status));
    }

    [Fact]
    public void DoesNotSilentlyMapUnknownStatus()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DemoStatus.From((OrchestrationStatus)999));
    }

    [Fact]
    public async Task EachActivityWaitsAtLeastSevenSeconds()
    {
        TaskActivity[] activities =
        [
            new PrepareDemoActivity(NullLogger<PrepareDemoActivity>.Instance),
            new ProcessDemoActivity(NullLogger<ProcessDemoActivity>.Instance),
            new CompleteDemoActivity(NullLogger<CompleteDemoActivity>.Instance)
        ];
        var context = new TaskContext(
            new OrchestrationInstance { InstanceId = "activity-delay-test" });

        await Task.WhenAll(activities.Select(async activity =>
        {
            var stopwatch = Stopwatch.StartNew();
            var output = await activity.RunAsync(context, "[\"\"]");
            Assert.True(stopwatch.Elapsed >= TimeSpan.FromSeconds(7));
            Assert.False(string.IsNullOrWhiteSpace(output));
        }));
    }
}
