# Durable Task Framework tutorial

A small .NET 10 / ASP.NET Core application using the **Durable Task Framework (DTF)** directly, with **Azure Storage** for durable queues, orchestration history, and instance state. This is not an Azure Functions application.

## Run locally

Prerequisites: .NET 10 SDK and an Azure Storage account supporting **Blob, Queue, and Table** services, with network access from your machine. The app creates the `DtfTutorialHub` task hub's resources automatically. The storage credential needs permission to create and access these resources.

No storage credentials or certificates are included. Configure the storage connection string with .NET user secrets before running locally. From this folder in PowerShell, use the following command with your own connection string (avoid recording the real value in shared shell history):

```powershell
dotnet user-secrets set "ConnectionStrings:DurableStorage" "<your-storage-connection-string>" --project .\DtfTutorial
dotnet run --project .\DtfTutorial --launch-profile http
```

The app listens at **http://localhost:5001** and opens Swagger at that address automatically in Development, whether started from the terminal or an IDE. The app handles browser launch itself to avoid opening duplicate tabs. If the browser does not open, browse to that URL. To disable automatic opening, set `Tutorial__OpenBrowser=false`.

The Development configuration loads only when the environment is `Development`, as set by both launch profiles. Debug builds also default to Development when launched directly without a profile or explicit environment. Explicit command-line environment settings override `DOTNET_ENVIRONMENT`, which overrides `ASPNETCORE_ENVIRONMENT`; Release builds retain the normal Production default. Settings are loaded from beside the executable rather than the current working directory, so launching from another folder works too. Rebuild after editing source configuration files to refresh their copies in the build output.

For other environments, configure `ConnectionStrings__DurableStorage` as an environment variable supplied by your deployment's secret store. User secrets and environment variables override JSON settings. User secrets are stored outside this workspace and are a local development convenience, not an encrypted vault. The Development file contains only non-secret settings; keep credentials out of configuration files, source control, logs, screenshots, and shared shell history. Local environment files, secret settings, and certificate/key files are excluded by `.gitignore`, but ignore rules do not remove previously tracked files or Git history. Rotate any previously embedded or shared storage key; removing local copies does not revoke it. HTTPS development certificates, if needed, belong in the machine's certificate store, not this workspace.

## Try the APIs

| Method | Path | Purpose |
| --- | --- | --- |
| POST | `/api/orchestrations` | Start one demo; no body required. Returns HTTP 202 with `{ "instanceId": "..." }` and a status URL in the `Location` header. |
| GET | `/api/orchestrations/status?instanceId=...` | Recover if necessary, confirm active worker pickup, and return `completed successfully`, `in progress`, or `failed`. |
| GET | `/api/orchestrations/debug?instanceId=...` | Return the execution ID, task hub, orchestration name, native DTF status, timestamps, input/output, failure details, and persisted history as a JSON array. |

GET endpoints use **query parameters**, not request bodies: Swagger/browser clients do not reliably support GET bodies. Unknown IDs return 404; blank IDs return 400. A newly submitted instance can briefly return 404 until its first state checkpoint is persisted; poll again shortly afterward. Storage errors return a problem response and are logged, not misreported as a workflow status.

In Swagger, use **Try it out** on the POST, copy the instance ID into either GET, and execute. The workflow normally takes **at least 21 seconds**, plus queue dispatch/checkpoint overhead. Run a GET while it executes to see `in progress`, then again to see `completed successfully`. Failed, canceled, and terminated DTF executions map to `failed`; pending, running, continued-as-new, and suspended executions map to `in progress`. Debug exposes the native status to distinguish these cases.

### Status GET with automatic recovery

The separate recovery POST has been removed. Call `GET /api/orchestrations/status?instanceId=your-instance-id`.

| Native DTF state | Behavior |
| --- | --- |
| Failed | Start from the beginning with a **new instance ID**, preserving name/version, input, and tags. Preserve the original failed history. Repeated polls of that failed execution reuse its same replacement instead of creating duplicates. |
| Suspended | Send a resume command to the existing instance, then confirm worker processing. |
| Pending, Running, ContinuedAsNew | Send a no-op external event to wake the orchestration worker; do not restart or duplicate activities. |
| Completed, Canceled, Terminated | Return the existing terminal status without starting or waking work. |

For active work, the GET waits up to **10 seconds** for its uniquely named `TutorialStatusCheck-...` event to appear in persisted DTF history. The tutorial orchestration ignores this event; its history entry confirms a worker processed the check, rather than merely accepting a queued message. Queue polling is capped at one second for local tutorial responsiveness; this increases idle storage polling compared with longer polling intervals.

An acknowledged response is HTTP 200:

```json
{
  "instanceId": "effective-instance-id",
  "status": "in progress",
  "originalInstanceId": "requested-instance-id",
  "executionId": "execution-id",
  "action": "none",
  "workerAcknowledged": true
}
```

`action` can be `none`, `recreated`, `existing replacement`, or `resumed`. Continue polling the returned **`instanceId`**, which changes after recreation. Terminal states return `workerAcknowledged: null` because no worker wake-up is required. If a replacement itself fails, querying its returned ID permits another recovery; querying the original ID continues to show that original execution's existing replacement.

If no worker acknowledges within the wait, the GET returns **503 Problem Details**, logs the failure, and includes the effective instance ID, original ID, action, and retry status URL. It does not misreport unconfirmed pickup as success or declare the workflow failed. Blank/missing IDs return 400; unknown IDs return 404. Request cancellation is propagated rather than reported as a worker timeout.

**This GET intentionally has side effects and sends `Cache-Control: no-store`.** Do not expose it to public crawlers, prefetching, or unauthenticated remote clients. Use the debug GET when you want read-only inspection. Each active status GET adds an event to history, so avoid excessive polling.

Worker acknowledgement proves orchestration dispatch, **not future activity progress**: it does not interrupt a running activity, reset queue visibility, break another worker's leases, or guarantee completion. After a host crash, in-flight activity redelivery can still depend on DTF lease/visibility timeouts. Recreation runs all activities again; it is not a rewind or a retry of only the failed activity. The tutorial's activities remain on the normal success path.

## Teaching walkthrough

```text
POST -> persist orchestration request -> return instanceId immediately
                    |
                    v
          DemoOrchestration
                    |
       PrepareDemoActivity   (wait 7 seconds)
                    |
       ProcessDemoActivity   (wait 7 seconds)
                    |
       CompleteDemoActivity  (wait 7 seconds)
                    |
                Completed
```

- `Program.cs`: Azure Storage backend, DTF registration, Swagger, and the endpoints.
- `OrchestrationRecovery.cs`: status GET recovery, replacement deduplication, and worker acknowledgement.
- `DurableTaskWorker.cs`: create storage resources and start/stop the worker with the web host.
- `DemoOrchestration.cs`: schedule three different activities sequentially.
- `DemoActivities.cs`: no business logic; each activity only logs, asynchronously waits seven seconds, and returns a teaching label.
- `ApiModels.cs`: small response models and the status mapping.

The orchestration uses only DTF scheduling APIs so it can **replay deterministically**. `Task.Delay` belongs in the activities, never the orchestration. Activity execution is **at least once**: a host restart can repeat an interrupted activity, including its wait. Real activities must therefore be idempotent. This tutorial deliberately has no retries or business logic.

State survives app restarts because it is stored in the Azure account, not process memory. Keep the account and `DurableTask:TaskHubName` unchanged, stop the app, restart it, and query a previous ID. In-flight instances resume after worker leases/queue visibility timeouts; resumption is not necessarily immediate. Never delete task hub resources while instances are running. The Azure backend may take additional time to dispatch activities or flush checkpoints.

## Validate

```powershell
dotnet build .\DtfTutorial.sln
dotnet test .\DtfTutorial.sln
```

Tests cover status mappings, measured minimum seven-second waits, automatic recovery, input/metadata preservation, replacement reuse, concurrent-creation handling, fresh worker acknowledgement, explicit timeout/cancellation behavior, validation, and read-only terminal statuses. They do not require Azure credentials.

**Local tutorial only:** endpoints and Swagger are intentionally unauthenticated, including the state-changing status GET and debug history. Do not deploy or expose the port publicly without authentication/authorization and a decision about which diagnostic data can be returned. No endpoint lists, cancels, or deletes instances.
