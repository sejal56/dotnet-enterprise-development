namespace BackgroundJobQueue;

/// <summary>
/// Runs several workers that read from the same queue and execute jobs concurrently.
/// Failed jobs are retried with exponential backoff up to MaxAttempts.
/// </summary>
public sealed class JobWorker
{
    private readonly JobQueue _queue;
    private readonly int _workerCount;
    private readonly TimeSpan _baseDelay;
    private readonly Action<string>? _log;

    public JobWorker(JobQueue queue, int workerCount = 2, TimeSpan? baseDelay = null, Action<string>? log = null)
    {
        _queue = queue;
        _workerCount = workerCount;
        _baseDelay = baseDelay ?? TimeSpan.FromMilliseconds(200);
        _log = log;
    }

    public Task RunAsync(CancellationToken ct = default)
    {
        var workers = Enumerable.Range(1, _workerCount).Select(id => RunOneAsync(id, ct));
        return Task.WhenAll(workers);
    }

    private async Task RunOneAsync(int workerId, CancellationToken ct)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(ct))
        {
            await ExecuteWithRetryAsync(workerId, job, ct);
        }
    }

    private async Task ExecuteWithRetryAsync(int workerId, Job job, CancellationToken ct)
    {
        while (true)
        {
            job.Attempts++;
            job.Status = JobStatus.Running;
            try
            {
                await job.Work(ct);
                job.Status = JobStatus.Succeeded;
                _log?.Invoke($"worker {workerId}: '{job.Name}' succeeded on attempt {job.Attempts}");
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                job.LastError = ex.Message;
                if (job.Attempts >= job.MaxAttempts)
                {
                    job.Status = JobStatus.Failed;
                    _log?.Invoke($"worker {workerId}: '{job.Name}' failed after {job.Attempts} attempts: {ex.Message}");
                    return;
                }

                job.Status = JobStatus.Retrying;
                var delay = _baseDelay * Math.Pow(2, job.Attempts - 1); // 1x, 2x, 4x ...
                _log?.Invoke($"worker {workerId}: '{job.Name}' failed (attempt {job.Attempts}), retrying in {delay.TotalMilliseconds:0} ms");
                await Task.Delay(delay, ct);
            }
        }
    }
}
