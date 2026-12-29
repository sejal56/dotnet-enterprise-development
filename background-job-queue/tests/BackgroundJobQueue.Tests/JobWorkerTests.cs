using BackgroundJobQueue;
using Xunit;

public class JobWorkerTests
{
    private static readonly TimeSpan NoDelay = TimeSpan.Zero;

    private static async Task<List<Job>> RunAllAsync(IEnumerable<Job> jobs, int workers = 2)
    {
        var queue = new JobQueue(capacity: 50);
        var list = jobs.ToList();
        foreach (var job in list) await queue.EnqueueAsync(job);
        queue.Complete();
        await new JobWorker(queue, workers, NoDelay).RunAsync();
        return list;
    }

    [Fact]
    public async Task SuccessfulJobRunsOnce()
    {
        var runs = 0;
        var job = new Job { Name = "ok", Work = _ => { Interlocked.Increment(ref runs); return Task.CompletedTask; } };

        await RunAllAsync([job]);

        Assert.Equal(JobStatus.Succeeded, job.Status);
        Assert.Equal(1, job.Attempts);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task TransientFailureIsRetriedThenSucceeds()
    {
        var attemptsBeforeSuccess = 2;
        var calls = 0;
        var job = new Job
        {
            Name = "flaky",
            Work = _ =>
            {
                calls++;
                if (calls <= attemptsBeforeSuccess) throw new InvalidOperationException("temporary");
                return Task.CompletedTask;
            },
        };

        await RunAllAsync([job]);

        Assert.Equal(JobStatus.Succeeded, job.Status);
        Assert.Equal(3, job.Attempts);
    }

    [Fact]
    public async Task JobFailingEveryTimeStopsAtMaxAttempts()
    {
        var job = new Job
        {
            Name = "broken",
            MaxAttempts = 3,
            Work = _ => throw new InvalidOperationException("always down"),
        };

        await RunAllAsync([job]);

        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Equal(3, job.Attempts);
        Assert.Equal("always down", job.LastError);
    }

    [Fact]
    public async Task AllJobsAreProcessedByMultipleWorkers()
    {
        var jobs = Enumerable.Range(1, 20)
            .Select(i => new Job { Name = $"job-{i}", Work = _ => Task.Delay(5) })
            .ToList();

        await RunAllAsync(jobs, workers: 4);

        Assert.All(jobs, j => Assert.Equal(JobStatus.Succeeded, j.Status));
    }

    [Fact]
    public async Task OneFailingJobDoesNotStopOtherJobs()
    {
        var bad = new Job { Name = "bad", MaxAttempts = 1, Work = _ => throw new Exception("boom") };
        var good = new Job { Name = "good", Work = _ => Task.CompletedTask };

        await RunAllAsync([bad, good], workers: 1);

        Assert.Equal(JobStatus.Failed, bad.Status);
        Assert.Equal(JobStatus.Succeeded, good.Status);
    }

    [Fact]
    public async Task BoundedQueueMakesProducerWaitUntilThereIsSpace()
    {
        var queue = new JobQueue(capacity: 1);
        var first = new Job { Name = "first", Work = _ => Task.CompletedTask };
        var second = new Job { Name = "second", Work = _ => Task.CompletedTask };

        await queue.EnqueueAsync(first);
        var pendingWrite = queue.EnqueueAsync(second).AsTask();
        Assert.False(pendingWrite.IsCompleted); // queue full: producer is waiting

        var consumed = await queue.Reader.ReadAsync();
        Assert.Same(first, consumed);
        await pendingWrite.WaitAsync(TimeSpan.FromSeconds(5)); // space freed: write completes
    }
}
