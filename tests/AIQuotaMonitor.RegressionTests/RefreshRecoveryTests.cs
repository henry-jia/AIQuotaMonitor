using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIQuotaMonitor;

internal static class RefreshRecoveryTests
{
    internal static async Task<(int Checks, List<string> Failures)> RunAsync()
    {
        var failures = new List<string>();
        int checks = 0;
        var service = new ServiceConfig { Name = "Codex Maja" };
        var neverCompletes = new TaskCompletionSource<ServiceScrapeResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        bool recovered = false;
        CancellationToken operationToken = default;

        checks++;
        var result = await ScrapeRecovery.RunAsync(
            service,
            ct =>
            {
                operationToken = ct;
                return neverCompletes.Task;
            },
            TimeSpan.FromMilliseconds(25),
            () => recovered = true,
            CancellationToken.None);

        if (!recovered || !operationToken.IsCancellationRequested || result.Status != ScrapeStatus.Error ||
            string.IsNullOrWhiteSpace(result.ErrorMessage) || !ReferenceEquals(service, result.Service))
            failures.Add("A hung scrape must time out, cancel the old operation, recover the browser engine, and return a visible service error.");
        neverCompletes.TrySetCanceled();

        checks++;
        bool recoveredAgain = false;
        var nextResult = await ScrapeRecovery.RunAsync(
            service,
            _ => Task.FromResult(new ServiceScrapeResult { Service = service, Status = ScrapeStatus.Ok }),
            TimeSpan.FromMilliseconds(250),
            () => recoveredAgain = true,
            CancellationToken.None);
        if (recoveredAgain || nextResult.Status != ScrapeStatus.Ok)
            failures.Add("The next service after a recovered scrape must be able to finish successfully.");

        return (checks, failures);
    }
}
