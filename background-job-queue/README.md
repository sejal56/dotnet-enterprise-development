# Background Job Queue with Retries (.NET)

## Purpose
Shows how to run slow work (sending emails, generating reports) outside the request path using a background queue with several workers. This is a common pattern in enterprise .NET applications and a frequent interview topic.

## Concept
- **Producer/consumer with `System.Threading.Channels`**: producers enqueue jobs, workers read them with `await foreach`.
- **Bounded channel = backpressure**: when the queue is full, `EnqueueAsync` waits instead of growing memory without limit.
- **Multiple workers**: several tasks read from the same channel and process jobs in parallel.
- **Retry with exponential backoff**: a failing job is retried up to `MaxAttempts`, waiting 1x, 2x, 4x ... the base delay between tries.
- **Graceful shutdown**: `Complete()` tells workers no more jobs are coming; they finish queued jobs and stop.
- One failing job never stops the others.

Stack: C# / .NET 10 (current LTS), xUnit for tests. Everything runs in memory; no external services or paid APIs.

## How to run
Requires the .NET 10 SDK.

```bash
dotnet run --project src/BackgroundJobQueue
```

The demo queues six "send email" jobs. Job 3 always fails and ends as `Failed` after 3 attempts; the others succeed.

## How to test
```bash
dotnet test
```

Tests cover success, retry-then-succeed, giving up after max attempts, parallel processing, isolation of failures, and backpressure on a full queue.
