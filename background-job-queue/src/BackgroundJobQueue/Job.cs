namespace BackgroundJobQueue;

public enum JobStatus { Pending, Running, Succeeded, Retrying, Failed }

/// <summary>A unit of background work, for example "send welcome email".</summary>
public sealed class Job
{
    public Guid Id { get; } = Guid.NewGuid();
    public required string Name { get; init; }
    public required Func<CancellationToken, Task> Work { get; init; }
    public int MaxAttempts { get; init; } = 3;
    public int Attempts { get; internal set; }
    public JobStatus Status { get; internal set; } = JobStatus.Pending;
    public string? LastError { get; internal set; }
}
