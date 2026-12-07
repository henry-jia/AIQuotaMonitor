using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AIQuotaMonitor;

/// <summary>Exercises the production scanners against screenshot-equivalent DOM and delayed rendering.</summary>
internal static class ChatGptDomSmoke
{
    internal static async Task<bool> RunAsync(string outputPath)
    {
        Window? host = null;
        WebView2? webView = null;
        var checks = new Dictionary<string, bool>();
        string? errorCode = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            string profilePath = Path.Combine(Path.GetTempPath(), "AIQuotaMonitor.ChatGptDomSmoke",
                Guid.NewGuid().ToString("N"), "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, profilePath);
            host = new Window
            {
                Width = 1280, Height = 800, Left = -32000, Top = -32000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
            };
            host.Show();
            webView = new WebView2();
            host.Content = webView;
            await webView.EnsureCoreWebView2Async(env);
            var wv = webView.CoreWebView2;
            var engine = new ScrapeEngine();
            var service = new ServiceConfig { ExtraWaitSeconds = 3 };

            async Task Navigate(string body)
            {
                var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnNavigation(object? sender, CoreWebView2NavigationCompletedEventArgs args) =>
                    navigation.TrySetResult(args.IsSuccess);
                wv.NavigationCompleted += OnNavigation;
                try
                {
                    wv.NavigateToString("<!doctype html><html><body>" + body + "</body></html>");
                    if (!await navigation.Task.WaitAsync(timeout.Token))
                        throw new InvalidOperationException("FixtureNavigationFailed");
                }
                finally { wv.NavigationCompleted -= OnNavigation; }
            }

            async Task CheckSubscription(string name, string body, DateTime? expiry, bool? auto, string? plan = null)
            {
                await Navigate(body);
                var sub = await engine.ScanSubscriptionAsync(wv, service, timeout.Token);
                checks[name] = sub?.ExpireAt?.LocalDateTime == expiry && sub?.AutoRenew == auto && sub?.PlanName == plan;
            }

            const string canceled = "Your plan is canceled and won't renew. You'll continue to have access to ChatGPT Pro 200 until";
            await CheckSubscription("billing-oct19", $"<h1>Billing</h1><section>ChatGPT Pro 200<p>{canceled}<br>Oct 19, 2026</p><button>Renew plan</button></section><aside>Transaction history<p>ChatGPT Pro 200 9/19/2026 Paid</p></aside>",
                new DateTime(2026, 10, 19), false);
            await CheckSubscription("billing-oct5", $"<h1>Billing</h1><section>ChatGPT Pro 200<p>{canceled}<br>Oct 5, 2026</p><button>Renew plan</button></section>",
                new DateTime(2026, 10, 5), false);
            await CheckSubscription("legacy-cancellation", "<section>Your plan will be canceled on October 19, 2026.</section>",
                new DateTime(2026, 10, 19), false);
            await CheckSubscription("delayed-expiry", "<section>Your plan is canceled and won't renew.<p id='detail'></p></section><script>setTimeout(function(){ document.getElementById('detail').textContent=\"You'll continue to have access to ChatGPT Pro 200 until Oct 19, 2026\"; },1200);</script>",
                new DateTime(2026, 10, 19), false);
            await CheckSubscription("unrelated-until-date", "<section>ChatGPT Pro 200</section><aside>Support available until Oct 30, 2026</aside>", null, null);
            await CheckSubscription("credits-reload-is-not-subscription", "<section>Credits 62,500 credits remaining <div>Automatic reload <input type='checkbox' checked></div></section>", null, null);
            await CheckSubscription("usage-free-plan", "<h1>Usage</h1><section><h2>Your plan</h2><p>ChatGPT Free</p><p>$0 / month</p><button>View plans</button></section><section><h2>Plan limits</h2><p>To increase usage, upgrade your plan</p></section>", null, null, "ChatGPT Free");
            await CheckSubscription("usage-paid-plan", "<h1>Usage</h1><section><h2>Your plan</h2><p>ChatGPT Plus</p><p>$20 / month</p><button>Manage subscription</button></section>", null, null, "ChatGPT Plus");

            async Task CheckResets(string name, string body, params string?[] dates)
            {
                await Navigate(body);
                var result = new ServiceScrapeResult { Service = service };
                await engine.ScanBonusResetsAsync(wv, result, timeout.Token);
                checks[name] = result.BonusResets.Count == dates.Length &&
                    result.BonusResets.Select(r => r.RawText).SequenceEqual(dates) &&
                    result.BonusResets.All(r => r.Count == 1);
            }

            const string header = "<h2>Usage limit resets</h2><p>Use a reset to restore your 5-hour limit, weekly limit, or both</p>";
            static string Row(string date) => $"<section><p>Full reset</p><p>Expires {date}</p><button>Use reset</button></section>";
            await CheckResets("available-three-date-only", header + "<div>Available 3 History</div>" + Row("October 5") + Row("October 23") + Row("October 30"),
                "October 5", "October 23", "October 30");
            await CheckResets("available-two-date-only", header + "<div>Available 2 History</div>" + Row("October 23") + Row("October 30"),
                "October 23", "October 30");
            await CheckResets("legacy-timed-resets", header + Row("Oct 4, 9:57 AM") + Row("Oct 5, 12:18 PM"),
                "Oct 4, 9:57 AM", "Oct 5, 12:18 PM");
            await CheckResets("explicit-year-and-24h", header + Row("October 23, 2026") + Row("Oct 30, 2026, 16:42"),
                "October 23, 2026", "Oct 30, 2026, 16:42");
            await CheckResets("no-cross-row-expiry", header + "<section><p>Full reset</p><button>Use reset</button></section>" + Row("October 23"),
                null, "October 23");
            await CheckResets("delayed-reset-list", header + "<div>Available 3 History</div><div id='rows'></div><script>setTimeout(function(){document.getElementById('rows').innerHTML=" +
                JsonSerializer.Serialize(Row("October 5") + Row("October 23") + Row("October 30")) + ";},1200);</script>",
                "October 5", "October 23", "October 30");
            await CheckResets("partial-reset", header + "<section>Partial reset<p>Expires October 23</p><button>Use reset</button></section>", "October 23");
            await CheckResets("available-zero", header + "<div>Available 0 History</div>");
            await CheckResets("available-zero-with-history", header + "<div>Available 0 History</div>" + Row("October 5"));
            await CheckResets("progressive-reset-list", header + "<div>Available 3 History</div><div id='rows'>" + Row("October 5") + "</div><script>setTimeout(function(){document.getElementById('rows').innerHTML=" +
                JsonSerializer.Serialize(Row("October 5") + Row("October 23") + Row("October 30")) + ";},1200);</script>",
                "October 5", "October 23", "October 30");
            await CheckResets("glm-page", "<section>用量重置额度<p>1次 未使用</p><p>周额度 1次</p></section>", (string?)null);

            async Task CheckCredits(string name, string body, long? balance, bool? auto)
            {
                await Navigate(body);
                var info = await engine.ScanCreditsAsync(wv, service, timeout.Token);
                checks[name] = balance == null
                    ? info == null
                    : info?.Balance == balance && info.AutoReload == auto;
            }

            const string creditHistory = "<h2>Credit usage history</h2><p>Nov 11, 2026</p><p>107 credits</p>";
            await CheckCredits("credits-off", "<section><h2>Credits</h2><p>50,167 credits remaining</p><div>Automatic reload <input type='checkbox'></div></section>" + creditHistory,
                50167, false);
            await CheckCredits("credits-on", "<section><h2>Credits</h2><p>62,500 credits remaining</p><div>Automatic reload <button role='switch' aria-checked='true'></button></div></section>",
                62500, true);
            await CheckCredits("credits-delayed", "<section><h2>Credits</h2><div id='credits'></div></section><script>setTimeout(function(){document.getElementById('credits').innerHTML=" +
                JsonSerializer.Serialize("<p>50,167 credits remaining</p><div>Automatic reload <input type='checkbox'></div>") + ";},1200);</script>",
                50167, false);
            await CheckCredits("credits-shadow-dom", "<div id='credit-host'></div><script>document.getElementById('credit-host').attachShadow({mode:'open'}).innerHTML=" +
                JsonSerializer.Serialize("<section><h2>Credits</h2><p>50,167 credits remaining</p><div>Automatic reload <input type='checkbox' checked></div></section>") + ";</script>",
                50167, true);
            await CheckCredits("credits-chinese", "<section><h2>Credits</h2><p>12,345 credits 剩余</p><div>自动充值 <input type='checkbox'></div></section>",
                12345, false);
            await CheckCredits("credits-history-is-not-balance", creditHistory, null, null);
            await Navigate("<section><p>50,167 credits remaining</p></section><section><h2>Credit usage history</h2><p>Nov 11, 2026</p><p>Codex</p><p>107 credits</p><p>Nov 10, 2026</p><p>23 credits</p></section>");
            var creditsWithHistory = await engine.ScanCreditsAsync(wv, service, timeout.Token);
            checks["credits-history-read"] = creditsWithHistory?.History.Count == 2 &&
                creditsWithHistory.History.Sum(e => e.Credits) == 130;

            await Navigate("""
                <section><p>50,167 credits remaining</p><div>Automatic reload <input type='checkbox'></div></section>
                <section><div><h2><span>Credit usage history</span></h2></div><div id='rows'></div>
                <button id='previous'>Previous</button><button id='next'>Next</button><span id='page'></span></section>
                <script>
                var page = 0;
                var pages = [
                  "<p>Nov 13, 2026</p><p>Desktop (Work)</p><p>57 credits</p><p>Nov 13, 2026</p><p>Desktop (Work)</p><p>178 credits</p><p>Nov 13, 2026</p><p>Desktop (Work)</p><p>90 credits</p><p>Nov 13, 2026</p><p>Web</p><p>22 credits</p>",
                  "<p>Nov 12, 2026</p><p>CLI</p><p>9 credits</p><p>Nov 12, 2026</p><p>Desktop (Work)</p><p>26 credits</p><p>Nov 12, 2026</p><p>Desktop (Work)</p><p>183 credits</p><p>Nov 12, 2026</p><p>Desktop (Work)</p><p>888 credits</p><p>Nov 12, 2026</p><p>Web</p><p>33 credits</p>",
                  "<p>Nov 11, 2026</p><p>CLI</p><p>27 credits</p><p>Nov 11, 2026</p><p>CLI</p><p>282 credits</p><p>Nov 11, 2026</p><p>Desktop (Work)</p><p>14 credits</p><p>Nov 11, 2026</p><p>Desktop (Work)</p><p>107 credits</p><p>Nov 11, 2026</p><p>Desktop (Work)</p><p>1,567 credits</p><p>Nov 11, 2026</p><p>Web</p><p>19 credits</p>"
                ];
                function render() {
                  document.getElementById('rows').innerHTML = pages[page];
                  document.getElementById('next').disabled = page === pages.length - 1;
                  document.getElementById('previous').disabled = page === 0;
                  document.getElementById('page').textContent = (page * 10 + 1) + '-' + (page * 10 + 10) + ' of 63 usage events';
                }
                document.getElementById('next').onclick = function () { page++; render(); };
                document.getElementById('previous').onclick = function () { page--; render(); };
                render();
                </script>
                """);
            var pagedCredits = await engine.ScanCreditsAsync(wv, service, timeout.Token);
            var pagedDays = CreditHistoryStore.AggregateDaily(pagedCredits?.History ?? new List<CreditUsageEntry>());
            checks["credits-history-pagination"] = pagedCredits?.HistoryComplete == true && pagedDays.Count == 3 &&
                pagedDays.Single(d => d.Day == new DateTime(2026, 11, 13)).Credits == 347 &&
                pagedDays.Single(d => d.Day == new DateTime(2026, 11, 12)).Credits == 1139 &&
                pagedDays.Single(d => d.Day == new DateTime(2026, 11, 11)).Credits == 2016;
        }
        catch (Exception ex) { errorCode = ex.GetType().Name; }
        finally
        {
            webView?.Dispose();
            host?.Close();
        }

        bool success = errorCode == null && checks.Count == 27 && checks.Values.All(v => v);
        string fullOutputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);
        File.WriteAllText(fullOutputPath, JsonSerializer.Serialize(new { success, checks, errorCode },
            new JsonSerializerOptions { WriteIndented = true }));
        return success;
    }
}
