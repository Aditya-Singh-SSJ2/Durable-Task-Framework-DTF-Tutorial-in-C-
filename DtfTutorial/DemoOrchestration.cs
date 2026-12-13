using DurableTask.Core;

namespace DtfTutorial;

public sealed class DemoOrchestration : TaskOrchestration<string, string>
{
    public override async Task<string> RunTask(OrchestrationContext context, string input)
    {
        // Orchestrations replay: keep waits and other non-deterministic work inside activities.
        await context.ScheduleTask<string>(typeof(PrepareDemoActivity), string.Empty);
        await context.ScheduleTask<string>(typeof(ProcessDemoActivity), string.Empty);
        await context.ScheduleTask<string>(typeof(CompleteDemoActivity), string.Empty);

        return "Demo completed successfully.";
    }
}
