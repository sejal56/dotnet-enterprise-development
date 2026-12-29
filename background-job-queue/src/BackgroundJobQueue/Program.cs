using BackgroundJobQueue;

// Demo: enqueue email jobs, process them with 3 workers, then shut down gracefully.
var queue = new JobQueue(capacity: 10);
var worker = new JobWorker(queue, workerCount: 3, baseDelay: TimeSpan.FromMilliseconds(100), log: Console.WriteLine);

var processing = worker.RunAsync();

var jobs = new List<Job>();
for (var i = 1; i <= 6; i++)
{
    var n = i;
    var job = new Job
    {
        Name = $"send-email-{n}",
        Work = async ct =>
        {
            await Task.Delay(50, ct); // pretend to call an email provider
            if (n == 3) throw new InvalidOperationException("SMTP server unavailable"); // always fails
            if (n == 5 && Random.Shared.Next(2) == 0) throw new TimeoutException("temporary timeout");
        },
    };
    jobs.Add(job);
    await queue.EnqueueAsync(job);
}

queue.Complete();   // no more jobs
await processing;   // wait until every queued job is done

Console.WriteLine();
Console.WriteLine("Summary:");
foreach (var job in jobs)
{
    Console.WriteLine($"  {job.Name,-14} {job.Status,-9} attempts={job.Attempts}");
}
