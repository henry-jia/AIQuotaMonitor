using System;
using System.Threading;
using System.Threading.Tasks;

namespace AIQuotaMonitor;

internal static class ScrapeRecovery
{
    internal static TimeSpan OverallTimeout(int navigationTimeoutSeconds, double extraWaitSeconds) =>
        TimeSpan.FromSeconds(Math.Max(60, navigationTimeoutSeconds * 4 + Math.Max(0, extraWaitSeconds) * 8));

    internal static async Task<ServiceScrapeResult> RunAsync(
        ServiceConfig service,
        Func<CancellationToken, Task<ServiceScrapeResult>> scrape,
        TimeSpan timeout,
        Action recover,
        CancellationToken shutdownToken)
    {
        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        Task<ServiceScrapeResult> scrapeTask = scrape(operationCts.Token);
        Task timeoutTask = Task.Delay(timeout, delayCts.Token);
        if (await Task.WhenAny(scrapeTask, timeoutTask) == scrapeTask)
        {
            delayCts.Cancel();
            return await scrapeTask;
        }

        operationCts.Cancel();
        ObserveLateFailure(scrapeTask);
        shutdownToken.ThrowIfCancellationRequested();
        recover();
        return new ServiceScrapeResult
        {
            Service = service,
            Status = ScrapeStatus.Error,
            ErrorMessage = I18n.T("scrape_operation_timeout", (int)Math.Ceiling(timeout.TotalSeconds)),
        };
    }

    private static void ObserveLateFailure(Task task) =>
        _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
