using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using AIQuotaMonitor;

internal static class ServiceCardPlanTests
{
    internal static (int Checks, List<string> Failures) Run()
    {
        int checks = 0;
        var failures = new List<string>();
        var thread = new Thread(() =>
        {
            try
            {
                I18n.Initialize(I18n.LangEn);
                var service = new ServiceConfig { Name = "Codex Maja", Url = "https://chatgpt.com/settings/usage" };
                var card = new ServiceCard();
                var badge = card.FindName("FreePlanBadge") as Border;
                var badgeText = card.FindName("FreePlanBadgeText") as TextBlock;
                Check(badge != null, "ChatGPT cards must include a Free-plan badge.");
                if (badge == null) return;

                card.Bind(new ServiceScrapeResult
                {
                    Service = service,
                    Subscription = new SubscriptionInfo { PlanName = "ChatGPT Free" },
                }, new AppConfig());
                Check(badge.Visibility == Visibility.Visible,
                    "A ChatGPT Free account must show its Free-plan badge.");
                Check(Equals(badge.ToolTip, I18n.T("free_plan_tip")),
                    "The Free-plan badge must explain the account state in a localized tooltip.");
                Check(badgeText?.Text == I18n.T("free_plan_badge"),
                    "The Free-plan badge text must come from the localized string tables.");

                card.Bind(new ServiceScrapeResult
                {
                    Service = service,
                    Subscription = new SubscriptionInfo { PlanName = "ChatGPT Plus" },
                }, new AppConfig());
                Check(badge.Visibility == Visibility.Collapsed,
                    "A paid ChatGPT account must not show the Free-plan badge.");
            }
            catch (Exception ex)
            {
                failures.Add($"Card plan UI test failed: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                I18n.Initialize(I18n.LangEn);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return (checks, failures);

        void Check(bool passed, string message)
        {
            checks++;
            if (!passed) failures.Add(message);
        }
    }
}
