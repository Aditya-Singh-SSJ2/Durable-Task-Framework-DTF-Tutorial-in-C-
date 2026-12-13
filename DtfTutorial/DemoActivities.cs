using DurableTask.Core;

namespace DtfTutorial;

// Demo activity 1: a placeholder for preparing work.
public sealed class PrepareDemoActivity(ILogger<PrepareDemoActivity> logger)
    : AsyncTaskActivity<string, string>
{
    protected override async Task<string> ExecuteAsync(TaskContext context, string input)
    {
        logger.LogInformation("Preparing demo for {InstanceId}", context.OrchestrationInstance.InstanceId);
        await Task.Delay(TimeSpan.FromSeconds(7));
        return "Preparation complete.";
    }
}

// Demo activity 2: a placeholder for processing work.
public sealed class ProcessDemoActivity(ILogger<ProcessDemoActivity> logger)
    : AsyncTaskActivity<string, string>
{
    protected override async Task<string> ExecuteAsync(TaskContext context, string input)
    {
        logger.LogInformation("Processing demo for {InstanceId}", context.OrchestrationInstance.InstanceId);
        await Task.Delay(TimeSpan.FromSeconds(7));
        return "Processing complete.";
    }
}

// Demo activity 3: a placeholder for finishing work.
public sealed class CompleteDemoActivity(ILogger<CompleteDemoActivity> logger)
    : AsyncTaskActivity<string, string>
{
    protected override async Task<string> ExecuteAsync(TaskContext context, string input)
    {
        logger.LogInformation("Completing demo for {InstanceId}", context.OrchestrationInstance.InstanceId);
        await Task.Delay(TimeSpan.FromSeconds(7));
        return "Completion complete.";
    }
}
