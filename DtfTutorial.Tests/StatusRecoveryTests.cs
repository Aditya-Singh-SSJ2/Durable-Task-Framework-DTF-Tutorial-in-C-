using System.Text.Json;
using DtfTutorial;
using DurableTask.Core;
using DurableTask.Core.Exceptions;
using DurableTask.Core.History;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Newtonsoft.Json.Linq;

namespace DtfTutorial.Tests;

public sealed class StatusRecoveryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task RejectsBlankIdsWithoutCallingStorage(string? instanceId)
    {
        var context = new TestContext();
        Assert.Equal(400, Assert.IsType<ProblemHttpResult>(
            await context.Recovery.GetStatusAsync(instanceId)).StatusCode);
        context.Storage.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReturnsNotFoundForUnknownInstance()
    {
        var context = new TestContext();
        Assert.Equal(404, Assert.IsType<ProblemHttpResult>(
            await context.Recovery.GetStatusAsync("unknown")).StatusCode);
    }

    [Theory]
    [InlineData(OrchestrationStatus.Pending)]
    [InlineData(OrchestrationStatus.Running)]
    [InlineData(OrchestrationStatus.ContinuedAsNew)]
    public async Task WakesActiveInstancesAndRequiresTheirHistoryAcknowledgement(OrchestrationStatus status)
    {
        var context = new TestContext(status);

        var response = Response(await context.Recovery.GetStatusAsync("original"));

        Assert.Equal("in progress", response.Status);
        Assert.True(response.WorkerAcknowledged);
        Assert.Equal("original", response.InstanceId);
        Assert.Equal("original-execution", response.ExecutionId);
        Assert.Empty(context.Starts);
        Assert.IsType<EventRaisedEvent>(Assert.Single(context.Messages).Event);
        context.Storage.Verify(s => s.GetOrchestrationHistoryAsync("original", "original-execution"),
            Times.Once);
    }

    [Theory]
    [InlineData(OrchestrationStatus.Completed, "completed successfully")]
    [InlineData(OrchestrationStatus.Canceled, "failed")]
    [InlineData(OrchestrationStatus.Terminated, "failed")]
    public async Task ReturnsTerminalStatusWithoutRestartingOrWaking(
        OrchestrationStatus status, string expected)
    {
        var context = new TestContext(status);

        var response = Response(await context.Recovery.GetStatusAsync("original"));

        Assert.Equal(expected, response.Status);
        Assert.Null(response.WorkerAcknowledged);
        Assert.Empty(context.Starts);
        Assert.Empty(context.Messages);
    }

    [Fact]
    public async Task ResumesSuspendedInstanceBeforeWakingIt()
    {
        var context = new TestContext(OrchestrationStatus.Suspended);

        var response = Response(await context.Recovery.GetStatusAsync("original"));

        Assert.Equal("resumed", response.Action);
        Assert.True(response.WorkerAcknowledged);
        Assert.Equal("original-execution", response.ExecutionId);
        Assert.IsType<ExecutionResumedEvent>(context.Messages[0].Event);
        Assert.IsType<EventRaisedEvent>(context.Messages[1].Event);
        Assert.Empty(context.Starts);
    }

    [Theory]
    [InlineData("\"demo input\"")]
    [InlineData("{\"sample\":42,\"items\":[1,2]}")]
    [InlineData("null")]
    [InlineData(null)]
    public async Task RecreatesFailedInstanceAndConfirmsWorkerPickup(string? input)
    {
        var context = new TestContext(OrchestrationStatus.Failed);
        context.States["original"].Input = input;

        var response = Response(await context.Recovery.GetStatusAsync("original"));

        Assert.Equal("recreated", response.Action);
        Assert.Equal("original", response.OriginalInstanceId);
        Assert.NotEqual("original", response.InstanceId);
        Assert.NotEqual("original-execution", response.ExecutionId);
        Assert.True(response.WorkerAcknowledged);
        Assert.Equal(OrchestrationStatus.Failed, context.States["original"].OrchestrationStatus);
        var message = Assert.Single(context.Starts);
        var started = Assert.IsType<ExecutionStartedEvent>(message.Event);
        Assert.Equal(typeof(DemoOrchestration).FullName, started.Name);
        Assert.Equal(string.Empty, started.Version);
        Assert.Equal("recovery-test", started.Tags["demo"]);
        if (input is null)
        {
            Assert.Null(started.Input);
        }
        else
        {
            Assert.True(JToken.DeepEquals(JToken.Parse(input), JToken.Parse(started.Input)));
        }
    }

    [Fact]
    public async Task RepeatedOriginalIdPollsReuseOneReplacementEvenAfterItCompletes()
    {
        var context = new TestContext(OrchestrationStatus.Failed);
        var first = Response(await context.Recovery.GetStatusAsync("original"));
        var second = Response(await context.Recovery.GetStatusAsync("original"));
        context.States[first.InstanceId].OrchestrationStatus = OrchestrationStatus.Completed;

        var third = Response(await context.Recovery.GetStatusAsync("original"));

        Assert.Equal(first.InstanceId, second.InstanceId);
        Assert.Equal(first.InstanceId, third.InstanceId);
        Assert.Equal("existing replacement", third.Action);
        Assert.Equal("completed successfully", third.Status);
        Assert.Single(context.Starts);
    }

    [Fact]
    public async Task HandlesAnotherRequestCreatingTheSameReplacement()
    {
        var context = new TestContext(OrchestrationStatus.Failed) { SimulateDuplicateCreation = true };
        var response = Response(await context.Recovery.GetStatusAsync("original"));
        Assert.Equal("existing replacement", response.Action);
        Assert.True(response.WorkerAcknowledged);
    }

    [Fact]
    public async Task DoesNotTreatOldHistoryAsCurrentWorkerAcknowledgement()
    {
        var context = new TestContext(OrchestrationStatus.Running) { AcknowledgeWakeup = false };

        var result = Assert.IsType<ProblemHttpResult>(
            await context.Recovery.GetStatusAsync("original"));

        Assert.Equal(503, result.StatusCode);
        Assert.Equal("original", result.ProblemDetails.Extensions["instanceId"]);
        Assert.Equal(false, result.ProblemDetails.Extensions["workerAcknowledged"]);
        Assert.Empty(context.Starts);
    }

    [Fact]
    public async Task RequestCancellationIsNotMisreportedAsWorkerTimeout()
    {
        var context = new TestContext(OrchestrationStatus.Running) { AcknowledgeWakeup = false };
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => context.Recovery.GetStatusAsync("original", cancellation.Token));
    }

    [Fact]
    public async Task StorageErrorsAreNotReportedAsSuccessfulPickup()
    {
        var context = new TestContext(OrchestrationStatus.Running);
        context.Storage.Setup(s => s.SendTaskOrchestrationMessageAsync(It.IsAny<TaskMessage>()))
            .ThrowsAsync(new InvalidOperationException("Storage unavailable."));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => context.Recovery.GetStatusAsync("original"));
    }

    private static StatusResponse Response(Microsoft.AspNetCore.Http.IResult result) =>
        Assert.IsType<StatusResponse>(Assert.IsType<Ok<StatusResponse>>(result).Value);

    private sealed class TestContext
    {
        public Dictionary<string, OrchestrationState> States { get; } = [];
        public List<TaskMessage> Messages { get; } = [];
        public List<TaskMessage> Starts { get; } = [];
        public Mock<IOrchestrationServiceClient> Storage { get; } = new(MockBehavior.Strict);
        public OrchestrationRecovery Recovery { get; }
        public bool AcknowledgeWakeup { get; init; } = true;
        public bool SimulateDuplicateCreation { get; init; }

        public TestContext(OrchestrationStatus? status = null)
        {
            if (status.HasValue)
            {
                States["original"] = new OrchestrationState
                {
                    OrchestrationInstance = new OrchestrationInstance
                    {
                        InstanceId = "original", ExecutionId = "original-execution"
                    },
                    Name = typeof(DemoOrchestration).FullName,
                    Version = string.Empty,
                    Input = "\"\"",
                    Tags = new Dictionary<string, string> { ["demo"] = "recovery-test" },
                    OrchestrationStatus = status.Value
                };
            }

            Storage.Setup(s => s.GetOrchestrationStateAsync(It.IsAny<string>(), false))
                .ReturnsAsync((string id, bool _) =>
                {
                    IList<OrchestrationState> states = States.TryGetValue(id, out var state) ? [state] : [];
                    return states;
                });
            Storage.Setup(s => s.SendTaskOrchestrationMessageAsync(It.IsAny<TaskMessage>()))
                .Callback<TaskMessage>(message =>
                {
                    Messages.Add(message);
                    if (message.Event is ExecutionResumedEvent)
                    {
                        States[message.OrchestrationInstance.InstanceId].OrchestrationStatus =
                            OrchestrationStatus.Running;
                    }
                })
                .Returns(Task.CompletedTask);
            Storage.Setup(s => s.GetOrchestrationHistoryAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync((string id, string _) => JsonSerializer.Serialize(
                    Messages.Where(m => AcknowledgeWakeup && m.OrchestrationInstance.InstanceId == id)
                        .Select(m => m.Event).OfType<EventRaisedEvent>()
                        .Select(e => new { e.Name })
                        .Prepend(new { Name = "TutorialStatusCheck-old-event" })));
            Storage.Setup(s => s.CreateTaskOrchestrationAsync(
                    It.IsAny<TaskMessage>(), It.IsAny<OrchestrationStatus[]>()))
                .Returns((TaskMessage message, OrchestrationStatus[] dedupeStatuses) =>
                {
                    Assert.Equal(Enum.GetValues<OrchestrationStatus>(), dedupeStatuses);
                    Starts.Add(message);
                    var started = Assert.IsType<ExecutionStartedEvent>(message.Event);
                    States[message.OrchestrationInstance.InstanceId] = new OrchestrationState
                    {
                        OrchestrationInstance = message.OrchestrationInstance,
                        Name = started.Name, Version = started.Version, Input = started.Input,
                        Tags = started.Tags, OrchestrationStatus = OrchestrationStatus.Running
                    };
                    if (SimulateDuplicateCreation)
                    {
                        throw new OrchestrationAlreadyExistsException("Created by another status GET.");
                    }
                    return Task.CompletedTask;
                });
            Recovery = new OrchestrationRecovery(new TaskHubClient(Storage.Object),
                NullLogger<OrchestrationRecovery>.Instance);
        }
    }
}
