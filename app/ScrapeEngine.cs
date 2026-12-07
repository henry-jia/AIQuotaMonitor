using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AIQuotaMonitor;

public class ScrapeException : Exception
{
    public ScrapeException(string message) : base(message) { }
}

/// <summary>
/// 抓取引擎：一个移出屏幕但保持 1280×800 正常视口的宿主窗口承载共享 WebView2
/// （视口不能小——懒加载 SPA 靠视口/可见性触发渲染）。默认所有服务共用一个用户数据目录
/// （同一域名只需登录一次）；服务开启「独立会话」（IsolatedSession）后改用按服务 Id 隔离的
/// 独立 profile 与 Cookie 存储，支持同一供应商的多账号。
/// 所有公开方法必须在 UI 线程调用；退出时调用 Dispose 释放。
/// </summary>
public sealed class ScrapeEngine
{
    /// <summary>一个浏览器会话：宿主窗口 + WebView2 + 环境 + Cookie 存储路径（null = 默认共享存储）。</summary>
    private sealed class BrowserSession
    {
        public string? CookiePath;
        public Window? Host;
        public WebView2? WebView;
        public CoreWebView2Environment? Env;
    }

    private readonly BrowserSession _shared = new();
    private readonly Dictionary<string, BrowserSession> _isolated = new();
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _scrapeLock = new(1, 1);

    public static string UserDataFolder =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AIQuotaMonitor", "WebView2UserData");

    /// <summary>独立会话的用户数据目录（与共享 profile 平级，互不嵌套避免 Chromium 锁冲突）。</summary>
    private static string IsolatedUserDataFolder(string serviceId) =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AIQuotaMonitor", "Sessions", serviceId);

    private static string IsolatedCookiePath(string serviceId) =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AIQuotaMonitor", $"cookies-{serviceId}.dat");

    public CoreWebView2Environment? Env => _shared.Env;
    internal string? SessionRestoreErrorCode { get; private set; }

    internal static bool IsChatGptUsage(ServiceConfig service)
    {
        if (!Uri.TryCreate(service.Url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("chatgpt.com", StringComparison.OrdinalIgnoreCase))
            return false;
        string path = uri.AbsolutePath.TrimEnd('/');
        if (path.Equals("/settings/usage", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/codex/settings/usage", StringComparison.OrdinalIgnoreCase))
            return true;
        string hashPath = uri.Fragment.TrimStart('#').TrimEnd('/').Split('?')[0];
        return path.Length == 0 && hashPath.Equals("settings/Usage", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Keep explicit overrides; ChatGPT usage pages have a known separate billing page.</summary>
    internal static string? GetSubscriptionUrl(ServiceConfig service)
    {
        if (!string.IsNullOrWhiteSpace(service.SubscriptionUrl)) return service.SubscriptionUrl;
        return IsChatGptUsage(service) ? "https://chatgpt.com/settings/billing" : null;
    }

    internal static SubscriptionInfo? MergeSubscriptionInfo(SubscriptionInfo? usage, SubscriptionInfo? billing)
    {
        if (usage == null) return billing;
        if (billing == null) return usage;
        return new SubscriptionInfo
        {
            PlanName = usage.PlanName ?? billing.PlanName,
            ExpireAt = billing.ExpireAt ?? usage.ExpireAt,
            AutoRenew = billing.AutoRenew ?? usage.AutoRenew,
        };
    }

    private IEnumerable<BrowserSession> AllSessions()
    {
        yield return _shared;
        foreach (var s in _isolated.Values) yield return s;
    }

    /// <summary>退出时调用：关闭全部 WebView2 与宿主窗口，避免 Chromium 子进程残留
    /// 锁住用户数据目录导致下次启动失败或 Cookie 存储损坏。</summary>
    public void Dispose()
    {
        foreach (var s in AllSessions())
        {
            try
            {
                s.WebView?.Dispose();
                s.Host?.Close();
            }
            catch
            {
                // 退出清理尽力而为
            }
        }
    }

    /// <summary>检测 WebView2 Runtime 是否可用，缺失时抛出带本地化提示的异常。</summary>
    public static void CheckRuntime()
    {
        try
        {
            CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            throw new ScrapeException(I18n.T("webview2_missing"));
        }
    }

    public async Task EnsureInitializedAsync()
    {
        if (_shared.WebView?.CoreWebView2 != null) return;
        await _initLock.WaitAsync();
        try
        {
            if (_shared.WebView?.CoreWebView2 != null) return;
            var restore = await InitSessionAsync(_shared, UserDataFolder);
            SessionRestoreErrorCode = restore.ErrorCode;
        }
        finally
        {
            _initLock.Release();
        }
    }

    /// <summary>按服务取浏览器会话：开启「独立会话」的服务用按服务 Id 隔离的 profile，
    /// 否则用共享 profile。登录窗口与抓取都走这里，保证两边落在同一会话上。</summary>
    private async Task<BrowserSession> GetSessionAsync(ServiceConfig? service)
    {
        if (service is not { IsolatedSession: true, Id: { Length: > 0 } id })
        {
            await EnsureInitializedAsync();
            return _shared;
        }
        if (_isolated.TryGetValue(id, out var existing) && existing.WebView?.CoreWebView2 != null)
            return existing;
        await _initLock.WaitAsync();
        try
        {
            if (!_isolated.TryGetValue(id, out var session))
                _isolated[id] = session = new BrowserSession { CookiePath = IsolatedCookiePath(id) };
            if (session.WebView?.CoreWebView2 != null) return session;
            await InitSessionAsync(session, IsolatedUserDataFolder(id));
            return session;
        }
        finally
        {
            _initLock.Release();
        }
    }

    /// <summary>登录窗口用：取该服务所属会话的环境（共享或独立），确保已初始化。</summary>
    public async Task<CoreWebView2Environment> GetEnvironmentForAsync(ServiceConfig service) =>
        (await GetSessionAsync(service)).Env!;

    /// <summary>初始化一个会话：建环境、宿主窗口与 WebView，还原该会话的 Cookie。
    /// 宿主窗口移出屏幕但保持正常视口尺寸——不能用 1x1/透明：懒加载的 SPA（如阿里云控制台
    /// 微前端）靠视口/可见性触发渲染，视口过小就不生成内容 DOM，抓取永远落空。
    /// Language 设为中文：让按浏览器语言渲染的网站（如 Kimi）直接显示中文页面。</summary>
    private async Task<CookiePersistenceResult> InitSessionAsync(BrowserSession session, string userDataFolder)
    {
        CheckRuntime();
        session.Env = await CoreWebView2Environment.CreateAsync(null, userDataFolder,
            new CoreWebView2EnvironmentOptions { Language = "zh-CN" });
        session.Host = new Window
        {
            Width = 1280,
            Height = 800,
            Left = -32000,
            Top = -32000,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        session.Host.Show();
        session.WebView = new WebView2();
        session.Host.Content = session.WebView;
        await session.WebView.EnsureCoreWebView2Async(session.Env);
        // 还原上次保存的 Cookie（含会话级登录票据，见 CookieStore 注释）
        return await CookieStore.RestoreAsync(session.WebView.CoreWebView2!, session.CookiePath);
    }

    /// <summary>抓取单个服务，单个服务失败不影响其他服务。
    /// fetchSubscription=false 时跳过订阅信息扫描（主窗口按缓存时效决定）。</summary>
    public async Task<ServiceScrapeResult> ScrapeAsync(ServiceConfig service, bool fetchSubscription = true,
        int timeoutSeconds = 30, CancellationToken ct = default)
    {
        var result = new ServiceScrapeResult { Service = service, Time = DateTimeOffset.Now };
        string? subscriptionUrl = GetSubscriptionUrl(service);
        CoreWebView2? wv = null;
        string? cookiePath = null;
        await _scrapeLock.WaitAsync(ct);
        try
        {
            var session = await GetSessionAsync(service);
            wv = session.WebView!.CoreWebView2!;
            cookiePath = session.CookiePath;

            // 1) 导航并等待完成（导航报错时检查页面实况，重定向链误报则继续）
            await NavigateAsync(wv, service.Url, timeoutSeconds, ct);

            // 2) 等待内容渲染：轮询任一定位文本出现即提前结束，「额外等待秒数」为超时上限
            await WaitForContentAsync(wv, service, ct);

            // 3) 未登录判定（配置了指示选择器时）
            if (!string.IsNullOrWhiteSpace(service.LoginIndicatorSelector))
            {
                string checkJs = $"(function(){{try{{return !!document.querySelector({JsString(service.LoginIndicatorSelector)})}}catch(e){{return false}}}})()";
                if (await EvalRawAsync(wv, checkJs) == "true")
                {
                    result.Status = ScrapeStatus.NeedLogin;
                    return result;
                }
            }

            // 4) 逐条规则提取
            foreach (var rule in service.Rules)
                result.Rules.Add(await ScrapeRuleAsync(wv, service, rule));

            // 4b) 全部抓不到：内容可能在跨域 iframe 里（同源策略导致 JS 读不到，
            //     登录窗口里能看到是因为渲染不受限）。把隐藏浏览器直接导航到
            //     读不到的 iframe 地址再抓一遍，任一 iframe 出数即采用
            bool navigatedIntoFrame = false;
            if (result.Rules.Count > 0 && result.Rules.TrueForAll(r => r.Percent == null))
            {
                foreach (var src in await GetUnreadableFrameSrcsAsync(wv))
                {
                    try
                    {
                        await NavigateAsync(wv, src, timeoutSeconds, ct);
                        await WaitForContentAsync(wv, service, ct);
                        var retry = new List<RuleResult>();
                        foreach (var rule in service.Rules)
                            retry.Add(await ScrapeRuleAsync(wv, service, rule));
                        if (retry.Any(r => r.Percent != null))
                        {
                            result.Rules = retry;
                            navigatedIntoFrame = true;
                            break;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // 单个 iframe 失败，继续下一个
                    }
                }
            }

            // 5) 汇总状态：所有规则都抓不到值时，区分「未登录」与「已登录但页面结构变化」——
            //    后者不该再引导用户去登录，而是说明定位文本失配并给「查看页面」入口
            if (result.Rules.Count > 0 && result.Rules.TrueForAll(r => r.Percent == null))
            {
                result.Status = ScrapeStatus.Error;
                // 页面实况：标题 + 正文开头 + 密码框数量。既附进错误信息，也用于登录态推断
                string? title = null, pageText = null;
                int pwdCount = 0;
                try
                {
                    const string infoJs =
                        "JSON.stringify({title:document.title||''," +
                        "text:((document.body&&document.body.innerText)||'').substring(0,300)," +
                        "pwd:document.querySelectorAll('input[type=password]').length})";
                    var info = await EvalStringAsync(wv, infoJs);
                    using var doc = JsonDocument.Parse(info);
                    title = doc.RootElement.GetProperty("title").GetString();
                    pageText = doc.RootElement.GetProperty("text").GetString();
                    pwdCount = doc.RootElement.GetProperty("pwd").GetInt32();
                }
                catch (JsonException) { /* JSON 损坏按「可能未登录」保守处理；其他异常（如 WebView 崩溃）外抛暴露真实原因 */ }

                // 登录态推断：配置了登录指示选择器且走到这里 = 指示未命中 = 已登录；
                // 页面有密码框，或短页面带登录关键词 → 大概率未登录；页面空白无法判断时保守归为未登录
                bool likelyLoggedOut;
                if (!string.IsNullOrWhiteSpace(service.LoginIndicatorSelector))
                    likelyLoggedOut = false;
                else if (string.IsNullOrWhiteSpace(pageText))
                    likelyLoggedOut = true;
                else
                {
                    bool loginHint = System.Text.RegularExpressions.Regex.IsMatch(
                        title + " " + pageText, @"登录|登陆|扫码|sign[\s-]?in|log[\s-]?in|password|密码",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    likelyLoggedOut = pwdCount > 0 || (pageText.Length < 800 && loginHint);
                }
                result.SuggestLogin = likelyLoggedOut;

                var sb = new System.Text.StringBuilder(
                    I18n.T(likelyLoggedOut ? "all_rules_failed" : "all_rules_failed_structure"));
                // 逐条规则的具体失败原因（配置错误、正则未命中等），不再被笼统提示吞掉
                foreach (var r in result.Rules.Where(r => r.Error != null))
                    sb.Append("\n" + I18n.T("rule_error_line", r.Label, r.Error!));
                if (!string.IsNullOrWhiteSpace(title)) sb.Append("\n" + I18n.T("page_title_line", title));
                if (!string.IsNullOrWhiteSpace(pageText))
                    sb.Append("\n" + I18n.T("page_body_line", pageText.Replace("\r", " ").Replace("\n", " ⏎ ")));
                sb.Append("\n" + I18n.T(likelyLoggedOut ? "error_footer" : "error_footer_view"));
                result.ErrorMessage = sb.ToString();
            }
            else
            {
                result.Status = ScrapeStatus.Ok;
            }

            // 6) 用量页补充扫描：Credits、赠送重置次数与订阅信息都必须在原用量页面上执行；
            //    4b 若导航进了跨域 iframe 须先回到原用量页，否则会扫到 iframe 页面
            if (result.Status == ScrapeStatus.Ok)
            {
                if (navigatedIntoFrame)
                {
                    try
                    {
                        await NavigateAsync(wv, service.Url, timeoutSeconds, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // 回不去就在当前页 best-effort 扫一次
                    }
                }
                if (fetchSubscription && (string.IsNullOrWhiteSpace(subscriptionUrl) || IsChatGptUsage(service)))
                {
                    result.Subscription = await ScanSubscriptionAsync(wv, service, ct);
                    if (result.Subscription != null)
                        result.SubscriptionFetchedAt = DateTimeOffset.Now;
                }
                if (IsChatGptUsage(service))
                    result.Credits = await ScanCreditsAsync(wv, service, ct);
                await ScanBonusResetsAsync(wv, result, ct);
                // 7) 独立订阅页（如智谱套餐概览、Codex Billing）：导航过去扫订阅信息
                if (fetchSubscription && !string.IsNullOrWhiteSpace(subscriptionUrl))
                {
                    try
                    {
                        await NavigateAsync(wv, subscriptionUrl!, timeoutSeconds, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // 订阅页打不开不影响配额结果，仍尝试在当前页扫一次
                    }
                    var billingSubscription = await ScanSubscriptionAsync(wv, service, ct);
                    result.Subscription = MergeSubscriptionInfo(result.Subscription, billingSubscription);
                    if (result.Subscription != null)
                        result.SubscriptionFetchedAt = DateTimeOffset.Now;
                }
            }

        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result.Status = ScrapeStatus.Error;
            result.ErrorMessage = ex.Message;
        }
        finally
        {
            // 所有结果都保存：登录重定向、页面改版、单条规则失败期间也可能刷新认证票据。
            // 服务端失效的 Cookie 即使保存也不会重新生效，因此不会绕过服务端过期策略。
            if (wv != null) await CookieStore.SaveAsync(wv, cookiePath, ct);
            _scrapeLock.Release();
        }
        return result;
    }

    /// <summary>登录窗口关闭或应用退出前保存所有已初始化会话（共享 + 各独立会话）的 Cookie。</summary>
    internal async Task<CookiePersistenceResult> SaveSessionAsync()
    {
        await _scrapeLock.WaitAsync();
        try
        {
            var first = CookiePersistenceResult.Ok();
            foreach (var s in AllSessions())
            {
                if (s.WebView?.CoreWebView2 is not { } wv) continue;
                var r = await CookieStore.SaveAsync(wv, s.CookiePath);
                if (!r.Success && first.Success) first = r;
            }
            return first;
        }
        finally
        {
            _scrapeLock.Release();
        }
    }

    /// <summary>同一文档（尤其 hash 路由）先离开旧页，确保重新读取登录后的状态与配额。
    /// 导航并等待完成；导航报错时检查页面实况（重定向链误报失败但页面已加载则继续）。
    /// 超时也先探页面实况：重 SPA（如 ChatGPT）的长连接/统计脚本可能拖住 load 事件，
    /// 内容其实早已渲染——此时继续抓取，而不是误报超时。</summary>
    internal async Task NavigateAsync(CoreWebView2 wv, string url, int timeoutSeconds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Navigate to the same URL or another hash route can retain the SPA's old document
        // and in-memory expired-session state, even after login in a sibling WebView.
        // Loading a blank document first keeps the profile/cookies, but discards that state.
        if (RequiresFreshDocument(wv.Source, url))
            await NavigateAsync(wv, "about:blank", timeoutSeconds, ct);

        var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong? navigationId = null;
        var requestedUri = new Uri(url, UriKind.Absolute);
        void OnStarting(object? s, CoreWebView2NavigationStartingEventArgs e)
        {
            if (navigationId == null && !e.IsRedirected &&
                Uri.TryCreate(e.Uri, UriKind.Absolute, out var startedUri) &&
                startedUri.AbsoluteUri == requestedUri.AbsoluteUri)
                navigationId = e.NavigationId;
        }
        void OnNav(object? s, CoreWebView2NavigationCompletedEventArgs e)
        {
            // Ignore completion of an older navigation canceled by the fresh-document load.
            if (e.NavigationId == navigationId) navDone.TrySetResult(e.IsSuccess);
        }
        wv.NavigationStarting += OnStarting;
        wv.NavigationCompleted += OnNav;
        // 取消时中止进行中的导航，避免 WebView 在后台继续加载、下次导航落在不确定状态
        using var stopOnCancel = ct.Register(() => { try { wv.Stop(); } catch { /* WebView 已 dispose 等 */ } });
        try
        {
            ct.ThrowIfCancellationRequested();
            wv.Navigate(url);
            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var timeout = Task.Delay(TimeSpan.FromSeconds(timeoutSeconds), delayCts.Token);
            bool completed = await Task.WhenAny(navDone.Task, timeout) == navDone.Task;
            if (completed)
            {
                delayCts.Cancel(); // 导航已完成，释放悬空计时器
                if (navDone.Task.Result) return;
            }

            // 失败或超时：等 1.5s 后探页面实况，有实质内容则继续（继续走内容轮询等渲染）
            await Task.Delay(TimeSpan.FromMilliseconds(1500), ct);
            const string stateJs =
                "JSON.stringify({url:location.href,title:document.title||''," +
                "len:((document.body&&document.body.innerText)||'').trim().length})";
            try
            {
                using var doc = JsonDocument.Parse(await EvalStringAsync(wv, stateJs));
                if (doc.RootElement.GetProperty("len").GetInt32() > 50) return;
                if (!completed)
                    throw new ScrapeException(I18n.T("page_load_timeout", timeoutSeconds));
                var finalUrl = doc.RootElement.GetProperty("url").GetString();
                var title = doc.RootElement.GetProperty("title").GetString();
                throw new ScrapeException(I18n.T("nav_failed_detail", finalUrl ?? "", title ?? ""));
            }
            catch (ScrapeException) { throw; }
            catch
            {
                throw new ScrapeException(completed ? I18n.T("nav_failed") : I18n.T("page_load_timeout", timeoutSeconds));
            }
        }
        finally
        {
            wv.NavigationStarting -= OnStarting;
            wv.NavigationCompleted -= OnNav;
        }
    }

    internal static bool RequiresFreshDocument(string currentUrl, string targetUrl) =>
        Uri.TryCreate(currentUrl, UriKind.Absolute, out var current) &&
        Uri.TryCreate(targetUrl, UriKind.Absolute, out var target) &&
        (target.Scheme == Uri.UriSchemeHttps || target.Scheme == Uri.UriSchemeHttp) &&
        current.GetLeftPart(UriPartial.Query) == target.GetLeftPart(UriPartial.Query);

    /// <summary>等待内容渲染：自动定位规则直接跑提取脚本，要求「成功且质量达标」
    /// （真实数值已渲染，而非进度条轴刻度先行出现）；选择器模式退化为定位文本出现即继续。</summary>
    private async Task WaitForContentAsync(CoreWebView2 wv, ServiceConfig service, CancellationToken ct)
    {
        if (service.Rules.Count == 0)
        {
            if (service.ExtraWaitSeconds > 0)
                await Task.Delay(TimeSpan.FromSeconds(service.ExtraWaitSeconds), ct);
            return;
        }
        var autoRule = service.Rules.FirstOrDefault(r => string.IsNullOrWhiteSpace(r.Selector));
        string? pollJs = null;
        if (autoRule == null)
        {
            var anchors = service.Rules
                .Select(r => string.IsNullOrWhiteSpace(r.MatchText) ? r.Label : r.MatchText!)
                .ToList();
            pollJs = $$"""
            (function () {
              try {
                var labels = {{JsonSerializer.Serialize(anchors)}}
                  .join("|").split("|")
                  .map(function (s) { return s.replace(/\s+/g, ""); })
                  .filter(function (s) { return s.length > 0; });
                // 收集主文档 + 同源 iframe + 开放的 shadow root（shadow root 无 body，用根节点文本）
                var docs = [document];
                for (var di = 0; di < docs.length; di++) {
                  var frames = docs[di].querySelectorAll("iframe");
                  for (var fi = 0; fi < frames.length; fi++) {
                    try { var cd = frames[fi].contentDocument; if (cd) docs.push(cd); } catch (e) {}
                  }
                  var els = docs[di].querySelectorAll("*");
                  for (var si = 0; si < els.length; si++) {
                    if (els[si].shadowRoot) docs.push(els[si].shadowRoot);
                  }
                }
                var t = "";
                for (var d0 = 0; d0 < docs.length; d0++) {
                  try { t += ((docs[d0].body && docs[d0].body.innerText) || docs[d0].textContent || ""); } catch (e) {}
                }
                t = t.replace(/\s+/g, "");
                for (var i = 0; i < labels.length; i++) { if (t.indexOf(labels[i]) >= 0) return "hit"; }
                return "";
              } catch (e) { return ""; }
            })()
            """;
        }
        var deadline = DateTime.Now + TimeSpan.FromSeconds(Math.Max(2, service.ExtraWaitSeconds));
        while (DateTime.Now < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            if (autoRule != null)
            {
                if (await PollQualityAsync(wv, autoRule)) break;
            }
            else if (await EvalStringAsync(wv, pollJs!) == "hit")
            {
                break;
            }
        }
    }

    /// <summary>订阅信息智能扫描：在页面全文（含同源 iframe）里识别当前方案、到期时间与自动续费状态。
    /// 扫描不到时按「额外等待秒数」轮询重试（SPA 异步渲染）。</summary>
    internal async Task<SubscriptionInfo?> ScanSubscriptionAsync(CoreWebView2 wv, ServiceConfig service, CancellationToken ct)
    {
        const string js = """
        (function () {
          try {
            var docs = [document];
            for (var di = 0; di < docs.length; di++) {
              var frames = docs[di].querySelectorAll("iframe");
              for (var fi = 0; fi < frames.length; fi++) {
                try { var cd = frames[fi].contentDocument; if (cd) docs.push(cd); } catch (e) {}
              }
              var els = docs[di].querySelectorAll("*");
              for (var si = 0; si < els.length; si++) {
                if (els[si].shadowRoot) docs.push(els[si].shadowRoot);
              }
            }
            var t = "";
            for (var d0 = 0; d0 < docs.length; d0++) { try { t += (((docs[d0].body && docs[d0].body.innerText) || docs[d0].textContent || "")) + "\n"; } catch (e) {} }

            // 到期时间：绝对日期 / 剩余天数 / 下次自动续费时间 / 英文 canceled/expires/renews
            var expire = "";
            var pats = [
              /(?:结束时间|到期时间|到期日|有效期至)\s*[：:]?\s*(\d{4}\s*[-/年]\s*\d{1,2}\s*[-/月]\s*\d{1,2}\s*日?(?:\s+\d{1,2}[:：]\d{2}(?:[:：]\d{2})?)?)/,
              /剩余(?:天数|时间)\s*[：:]?\s*(\d+)\s*天/,
              /下次自动续费时间\s*[：:]\s*(\d{4}\s*[-/年]\s*\d{1,2}\s*[-/月]\s*\d{1,2}\s*日?)/,
              /(\d{1,2}\s*月\s*\d{1,2}\s*日)\s*自动续费/,
              /将于\s*(\d{4}\s*年\s*\d{1,2}\s*月\s*\d{1,2}\s*日(?:\s*\d{1,2}[:：]\d{2})?)\s*(?:取消|到期|续费|续订)/,
              /(?:will be canceled on|cancels? on|expires? on|renews? on)\s+([A-Za-z]+\s+\d{1,2},?\s+\d{4})/i,
              /continue\s+to\s+have\s+access\s+to\s+[^\n.]{1,80}?\s+until\s+([A-Za-z]+\s+\d{1,2},?\s+\d{4})/i
            ];
            for (var i = 0; i < pats.length; i++) { var m = t.match(pats[i]); if (m) { expire = m[1].trim(); break; } }

            // 自动续费：先查文本（注意排除「未开启」「开启自动续费」按钮文案），再查开关控件状态
            var auto = "";
            if (/自动续费[\s\S]{0,10}(未开启|未开通|已关闭|关闭)/.test(t) ||
                /(?:套餐|订阅|计划|plan)[\s\S]{0,15}(已取消|将被取消|取消)|(?:不会|不再)自动续费/i.test(t) ||
                /will be cancel[le]+d|cancellation effective|(?:plan|subscription)\s+is\s+cancel[le]+d|won['’]t\s+renew|will\s+not\s+renew/i.test(t)) auto = "off";
            else if (/自动续费[\s\S]{0,10}(?<!未)(已开启|开启)/.test(t)) auto = "on";
            else if (/下次自动续费时间|\d{1,2}\s*月\s*\d{1,2}\s*日\s*自动续费|将自动续费|自动续费中|会自动续费|自动续订|renews automatically|auto-?renew(al)?\s*(is\s+)?on|next billing/i.test(t)) auto = "on";
            if (!auto) {
              var all = document.querySelectorAll("body *");
              for (var i = 0; i < all.length; i++) {
                var txt = (all[i].innerText || "").replace(/\s+/g, "");
                if (!txt || txt.length > 12 || txt.indexOf("自动续费") < 0) continue;
                var scope = all[i].parentElement || all[i];
                var sw = scope.querySelector("[role=switch], input[type=checkbox], [aria-checked]");
                if (sw) {
                  auto = (sw.getAttribute("aria-checked") === "true" || sw.checked === true) ? "on" : "off";
                  break;
                }
                var sw2 = scope.querySelector("[class*=switch], [class*=Switch], [class*=toggle], [class*=Toggle]");
                if (sw2) {
                  auto = /on|active|checked/i.test(String(sw2.className || "")) ? "on" : "off";
                  break;
                }
              }
            }
            var plan = "";
            var pm = t.match(/(?:^|\r?\n)\s*(?:Your plan|你的方案|你的计划)\s*\r?\n\s*(ChatGPT\s+(?:Free|Plus|Pro|Team|Business|Enterprise)(?:\s+\d+)?)\s*(?:\r?\n|$)/i);
            if (pm) plan = pm[1].replace(/\s+/g, " ").trim();
            return JSON.stringify({ expire: expire, auto: auto, plan: plan });
          } catch (e) { return JSON.stringify({ expire: "", auto: "", plan: "" }); }
        })()
        """;

        var deadline = DateTime.Now + TimeSpan.FromSeconds(Math.Max(2, service.ExtraWaitSeconds));
        string expireText = "", autoText = "", planText = "";
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var doc = JsonDocument.Parse(await EvalStringAsync(wv, js));
                var scannedExpire = doc.RootElement.GetProperty("expire").GetString();
                var scannedAuto = doc.RootElement.GetProperty("auto").GetString();
                var scannedPlan = doc.RootElement.TryGetProperty("plan", out var plan) ? plan.GetString() : null;
                if (!string.IsNullOrEmpty(scannedExpire)) expireText = scannedExpire;
                if (!string.IsNullOrEmpty(scannedAuto)) autoText = scannedAuto;
                if (!string.IsNullOrEmpty(scannedPlan)) planText = scannedPlan;
            }
            catch { /* 本轮扫描失败，按超时重试 */ }

            // Renewal state can render before the expiry; do not cache a partial result for six hours.
            bool freePlan = planText.Contains("Free", StringComparison.OrdinalIgnoreCase);
            if (freePlan || (!string.IsNullOrEmpty(expireText) && !string.IsNullOrEmpty(autoText)) || DateTime.Now >= deadline)
            {
                if (string.IsNullOrEmpty(expireText) && string.IsNullOrEmpty(autoText) && string.IsNullOrEmpty(planText)) return null;
                var now = DateTime.Now;
                var info = new SubscriptionInfo { PlanName = string.IsNullOrEmpty(planText) ? null : planText };
                if (!string.IsNullOrEmpty(expireText))
                {
                    info.ExpireAt = System.Text.RegularExpressions.Regex.IsMatch(expireText, @"^\d{1,4}$")
                        ? now.AddDays(int.Parse(expireText))   // 「剩余天数 31 天」这类纯数字
                        : ResetTimeParser.Parse(expireText, now);
                }
                info.AutoRenew = autoText switch { "on" => true, "off" => false, _ => null };
                return info.ExpireAt == null && info.AutoRenew == null && info.PlanName == null ? null : info;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        }
    }

    // ---------- Codex Credits ----------

    private const string CreditsPageScanScript = """
    (function () {
      try {
        function collectDocs(root) {
          var docs = [root];
          for (var di = 0; di < docs.length; di++) {
            var frames = docs[di].querySelectorAll("iframe");
            for (var fi = 0; fi < frames.length; fi++) {
              try { var cd = frames[fi].contentDocument; if (cd) docs.push(cd); } catch (e) {}
            }
            var els = docs[di].querySelectorAll("*");
            for (var si = 0; si < els.length; si++) {
              if (els[si].shadowRoot) docs.push(els[si].shadowRoot);
            }
          }
          return docs;
        }
        function parentOf(el) {
          if (!el) return null;
          if (el.parentElement) return el.parentElement;
          try { var r = el.getRootNode && el.getRootNode(); if (r && r.host) return r.host; } catch (e) {}
          return null;
        }
        var docs = collectDocs(document);
        var t = "";
        for (var d0 = 0; d0 < docs.length; d0++) {
          try { t += (((docs[d0].body && docs[d0].body.innerText) || docs[d0].textContent || "")) + "\n"; } catch (e) {}
        }
        // Only the balance says "credits remaining"; history entries say "N credits".
        var m = t.match(/([\d,]+)\s+credits\s+remaining/i) ||
          t.match(/([\d,]+)\s*(?:credits|积分)\s*剩余/i) ||
          t.match(/剩余\s*([\d,]+)\s*(?:credits|积分)/i);
        var auto = "";
        for (var d = 0; d < docs.length && !auto; d++) {
          var all = docs[d].querySelectorAll("*");
          for (var i = 0; i < all.length; i++) {
            var label = (all[i].innerText || "").replace(/\s+/g, "");
            if (!/^Automaticreload$/i.test(label) && label !== "自动充值" && label !== "自动重新加载") continue;
            var node = all[i];
            for (var depth = 0; depth <= 4 && node; depth++) {
              var sw = node.querySelector("[role=switch], input[type=checkbox], [aria-checked]");
              if (sw) {
                auto = (sw.getAttribute("aria-checked") === "true" || sw.checked === true) ? "on" : "off";
                break;
              }
              node = parentOf(node);
            }
            if (auto) break;
          }
        }
        if (!auto) {
          var am = t.match(/Automatic\s+reload[\s\S]{0,30}?\b(On|Off)\b/i);
          if (am) auto = am[1].toLowerCase();
        }
        var history = [];
        var historyNext = false;
        for (var hd = 0; hd < docs.length; hd++) {
          var headings = docs[hd].querySelectorAll("*");
          for (var hi = 0; hi < headings.length; hi++) {
            var heading = (headings[hi].innerText || "").trim();
            if (!/^Credit usage history$/i.test(heading) && !/^Credits? 使用(?:历史|记录)$/.test(heading) && heading !== "积分使用记录") continue;
            var container = parentOf(headings[hi]);
            for (var depth = 0; depth <= 5 && container; depth++) {
              var text = (container.innerText || "").trim();
              if (/(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\s+\d{1,2}|\d{4}[-/年]\d{1,2}/i.test(text) && /[\d,]+\s*(?:credits?|积分)/i.test(text)) {
                history.push(text);
                var pageButtons = container.querySelectorAll("button, [role=button]");
                for (var pb = 0; pb < pageButtons.length; pb++) {
                  var pageLabel = (pageButtons[pb].innerText || "").trim();
                  if (!/^(?:Next|下一页|下一頁)$/i.test(pageLabel)) continue;
                  if (pageButtons[pb].disabled !== true && pageButtons[pb].getAttribute("aria-disabled") !== "true") historyNext = true;
                }
                break;
              }
              container = parentOf(container);
            }
          }
        }
        return JSON.stringify({ balance: m ? m[1] : "", auto: auto, history: history, historyNext: historyNext });
      } catch (e) { return JSON.stringify({ balance: "", auto: "" }); }
    })()
    """;

    private const string CreditHistoryNextPageScript = """
    (function () {
      try {
        function collectDocs(root) {
          var docs = [root];
          for (var di = 0; di < docs.length; di++) {
            var frames = docs[di].querySelectorAll("iframe");
            for (var fi = 0; fi < frames.length; fi++) {
              try { var cd = frames[fi].contentDocument; if (cd) docs.push(cd); } catch (e) {}
            }
            var els = docs[di].querySelectorAll("*");
            for (var si = 0; si < els.length; si++) {
              if (els[si].shadowRoot) docs.push(els[si].shadowRoot);
            }
          }
          return docs;
        }
        function parentOf(el) {
          if (!el) return null;
          if (el.parentElement) return el.parentElement;
          try { var r = el.getRootNode && el.getRootNode(); if (r && r.host) return r.host; } catch (e) {}
          return null;
        }
        var docs = collectDocs(document);
        for (var hd = 0; hd < docs.length; hd++) {
          var headings = docs[hd].querySelectorAll("*");
          for (var hi = 0; hi < headings.length; hi++) {
            var heading = (headings[hi].innerText || "").trim();
            if (!/^Credit usage history$/i.test(heading) && !/^Credits? 使用(?:历史|记录)$/.test(heading) && heading !== "积分使用记录") continue;
            var container = parentOf(headings[hi]);
            for (var depth = 0; depth <= 5 && container; depth++) {
              var text = (container.innerText || "").trim();
              if (!/(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\s+\d{1,2}|\d{4}[-/年]\d{1,2}/i.test(text) || !/[\d,]+\s*(?:credits?|积分)/i.test(text)) {
                container = parentOf(container);
                continue;
              }
              var buttons = container.querySelectorAll("button, [role=button]");
              for (var bi = 0; bi < buttons.length; bi++) {
                var label = (buttons[bi].innerText || "").trim();
                if (!/^(?:Next|下一页|下一頁)$/i.test(label)) continue;
                if (buttons[bi].disabled === true || buttons[bi].getAttribute("aria-disabled") === "true") continue;
                buttons[bi].click();
                return "next";
              }
              return "";
            }
          }
        }
        return "";
      } catch (e) { return ""; }
    })()
    """;

    internal async Task<CreditBalanceInfo?> ScanCreditsAsync(CoreWebView2 wv, ServiceConfig service, CancellationToken ct)
    {
        try
        {
            var deadline = DateTime.Now + TimeSpan.FromSeconds(Math.Max(2, service.ExtraWaitSeconds));
            CreditBalanceInfo? latest = null;
            string payload = "";
            var now = DateTimeOffset.Now;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                now = DateTimeOffset.Now;
                payload = await EvalStringAsync(wv, CreditsPageScanScript);
                var current = ParseCreditsPayload(payload, now);
                if (current != null) latest = current;
                if ((latest?.AutoReload != null && latest.Balance >= 0) || DateTime.Now >= deadline) break;
                await Task.Delay(500, ct);
            }
            if (latest == null) return null;

            var pagePayloads = new List<string>();
            var fingerprints = new HashSet<string>(StringComparer.Ordinal);
            bool historyComplete = false;
            var crawlDeadline = DateTime.Now + TimeSpan.FromSeconds(Math.Max(10, service.ExtraWaitSeconds * 3));
            for (int page = 0; page < 100; page++)
            {
                ct.ThrowIfCancellationRequested();
                if (!TryGetCreditHistoryPage(payload, out string fingerprint, out bool hasNext)) break;
                pagePayloads.Add(payload);
                if (!hasNext)
                {
                    historyComplete = true;
                    break;
                }
                if (!fingerprints.Add(fingerprint) || DateTime.Now >= crawlDeadline) break;
                if (await EvalStringAsync(wv, CreditHistoryNextPageScript) != "next") break;

                string previousFingerprint = fingerprint;
                string nextPayload = "";
                while (DateTime.Now < crawlDeadline)
                {
                    await Task.Delay(250, ct);
                    string candidate = await EvalStringAsync(wv, CreditsPageScanScript);
                    if (TryGetCreditHistoryPage(candidate, out string nextFingerprint, out _) &&
                        nextFingerprint != previousFingerprint)
                    {
                        nextPayload = candidate;
                        break;
                    }
                }
                if (nextPayload.Length == 0) break;
                payload = nextPayload;
            }
            latest.History = ParseCreditHistoryPagePayloads(pagePayloads, now);
            latest.HistoryComplete = historyComplete;
            return latest;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static bool TryGetCreditHistoryPage(string payload, out string fingerprint, out bool hasNext)
    {
        fingerprint = "";
        hasNext = false;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (!root.TryGetProperty("history", out var history) || history.ValueKind != JsonValueKind.Array ||
                history.GetArrayLength() == 0) return false;
            fingerprint = string.Join("\u001f", history.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()));
            if (root.TryGetProperty("historyNext", out var next) && next.ValueKind == JsonValueKind.True)
                hasNext = true;
            return fingerprint.Length > 0;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static List<CreditUsageEntry> ParseCreditHistoryPagePayloads(IEnumerable<string> payloads, DateTimeOffset now)
    {
        var result = new List<CreditUsageEntry>();
        var occurrences = new Dictionary<string, int>();
        foreach (string payload in payloads)
        {
            foreach (var entry in ParseCreditHistoryPayload(payload, now))
            {
                string signature = CreditHistorySignature(entry.Day, entry.Credits, entry.Description);
                occurrences.TryGetValue(signature, out int occurrence);
                occurrences[signature] = occurrence + 1;
                entry.Key = $"{signature}|{occurrence}";
                result.Add(entry);
            }
        }
        return result;
    }

    private static string CreditHistorySignature(DateTime day, long credits, string? description) =>
        $"{day:yyyy-MM-dd}|{credits}|{(description ?? "").ToLowerInvariant()}";

    internal static CreditBalanceInfo? ParseCreditsPayload(string payload, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            string balance = root.TryGetProperty("balance", out var b) && b.ValueKind == JsonValueKind.String
                ? b.GetString() ?? "" : "";
            if (!long.TryParse(balance.Replace(",", ""), NumberStyles.None, CultureInfo.InvariantCulture, out long value))
                return null;
            string auto = root.TryGetProperty("auto", out var a) && a.ValueKind == JsonValueKind.String
                ? a.GetString() ?? "" : "";
            return new CreditBalanceInfo
            {
                Balance = value,
                AutoReload = auto switch { "on" => true, "off" => false, _ => null },
                FetchedAt = now,
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    internal static List<CreditUsageEntry> ParseCreditHistoryPayload(string payload, DateTimeOffset now)
    {
        var result = new List<CreditUsageEntry>();
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (!doc.RootElement.TryGetProperty("history", out var history) || history.ValueKind != JsonValueKind.Array)
                return result;
            var occurrences = new Dictionary<string, int>();
            var capturedContainers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in history.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                string capturedText = item.GetString() ?? "";
                if (!capturedContainers.Add(capturedText)) continue;
                DateTime? day = null;
                var description = new List<string>();
                foreach (string rawLine in capturedText.Split('\n'))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0) continue;
                    if (TryParseCreditDay(line, now, out var parsedDay))
                    {
                        day = parsedDay;
                        description.Clear();
                        continue;
                    }
                    var amount = Regex.Match(line, @"^([\d,]+)\s*(?:credits?|积分)$", RegexOptions.IgnoreCase);
                    if (day == null || !amount.Success) continue;
                    if (!long.TryParse(amount.Groups[1].Value.Replace(",", ""), NumberStyles.None,
                            CultureInfo.InvariantCulture, out long credits) || credits <= 0) continue;
                    string text = string.Join(" · ", description).Trim();
                    string signature = $"{day:yyyy-MM-dd}|{credits}|{text.ToLowerInvariant()}";
                    occurrences.TryGetValue(signature, out int occurrence);
                    occurrences[signature] = occurrence + 1;
                    result.Add(new CreditUsageEntry
                    {
                        Key = $"{signature}|{occurrence}",
                        Day = day.Value,
                        Credits = credits,
                        Description = string.IsNullOrWhiteSpace(text) ? null : text,
                    });
                    description.Clear();
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return new List<CreditUsageEntry>();
        }
        return result;
    }

    private static bool TryParseCreditDay(string line, DateTimeOffset now, out DateTime day)
    {
        string[] formats =
        {
            "MMM d, yyyy", "MMMM d, yyyy", "MMM d", "MMMM d",
            "yyyy-MM-dd", "yyyy/MM/dd", "M/d/yyyy", "MM/dd/yyyy", "yyyy年M月d日",
        };
        bool relative = line.Equals("Today", StringComparison.OrdinalIgnoreCase) || line == "今天" ||
            line.Equals("Yesterday", StringComparison.OrdinalIgnoreCase) || line == "昨天";
        if (relative)
        {
            day = now.LocalDateTime.Date.AddDays(line.Equals("Yesterday", StringComparison.OrdinalIgnoreCase) || line == "昨天" ? -1 : 0);
            return true;
        }
        if (DateTime.TryParseExact(line, formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces, out day) ||
            DateTime.TryParseExact(line, formats, CultureInfo.CurrentCulture,
                DateTimeStyles.AllowWhiteSpaces, out day))
        {
            if (day.Year == 1) day = new DateTime(now.Year, day.Month, day.Day);
            if (!Regex.IsMatch(line, @"\d{4}") && day > now.LocalDateTime.Date.AddDays(1)) day = day.AddYears(-1);
            day = DateTime.SpecifyKind(day.Date, DateTimeKind.Local);
            return true;
        }
        day = default;
        return false;
    }

    // ---------- 赠送重置次数（Codex「Usage limit resets」/ 智谱「用量重置额度」） ----------

    /// <summary>页面扫描：Codex 直列每条重置与到期时间（可多条）；智谱只显示次数，
    /// 并探测「重置管理」按钮（到期时间在弹层里）。</summary>
    private const string BonusPageScanScript = """
    (function () {
      try {
        function collectDocs(root) {
          var docs = [root];
          for (var di = 0; di < docs.length; di++) {
            var frames = docs[di].querySelectorAll("iframe");
            for (var fi = 0; fi < frames.length; fi++) {
              try { var cd = frames[fi].contentDocument; if (cd) docs.push(cd); } catch (e) {}
            }
            var els = docs[di].querySelectorAll("*");
            for (var si = 0; si < els.length; si++) {
              if (els[si].shadowRoot) docs.push(els[si].shadowRoot);
            }
          }
          return docs;
        }
        var docs = collectDocs(document);
        var t = "";
        for (var d0 = 0; d0 < docs.length; d0++) { try { t += (((docs[d0].body && docs[d0].body.innerText) || docs[d0].textContent || "")) + "\n"; } catch (e) {} }
        var entries = [];
        var i, m;
        // Read each row separately so a missing expiry never borrows the next row's date.
        // New pages show "Expires October 5"; older pages include a year and/or time.
        var reCodex = /\b(full|partial)\s+reset\b((?:(?!\b(?:full|partial)\s+reset\b)[\s\S]){0,160})/ig;
        var reExpiry = /\bexpires\s+([A-Za-z]{3,9}\.?\s+\d{1,2}(?:st|nd|rd|th)?(?:,?\s+\d{4})?(?:,?\s+\d{1,2}:\d{2}\s*(?:[AP]M)?)?)/i;
        while ((m = reCodex.exec(t)) !== null && entries.length < 10) {
          var expiry = m[2].match(reExpiry);
          entries.push({ scope: m[1].toLowerCase() + " reset", count: 1, expire: expiry ? expiry[1].trim() : "" });
        }
        var availableMatch = t.match(/\bavailable\s+(\d+)\b/i);
        var available = availableMatch ? parseInt(availableMatch[1], 10) : -1;
        if (available === 0) entries = [];
        // 智谱 GLM：「用量重置额度」区块直显「N次 未使用」与「周额度 N次」
        var glm = { count: 0, scopes: [] };
        var gi = t.indexOf("用量重置额度");
        if (gi >= 0) {
          var seg = t.substring(gi, gi + 400);
          var mc = seg.match(/(\d+)\s*次\s*未使用/);
          if (mc) glm.count = parseInt(mc[1], 10);
          var reScope = /(周额度|MCP\s*每月额度|5\s*(?:小时|h)\s*额度|月额度)[\s\S]{0,12}?(\d+)\s*次/g;
          while ((m = reScope.exec(seg)) !== null && glm.scopes.length < 6) {
            glm.scopes.push({ scope: m[1].replace(/\s+/g, ""), count: parseInt(m[2], 10) });
          }
        }
        // 「重置管理」按钮：点开弹层才看得到每条的到期时间
        var manage = false;
        if (gi >= 0) {
          var cands = document.querySelectorAll("button, [role=button], a, span, div");
          for (i = 0; i < cands.length; i++) {
            var tx = (cands[i].innerText || "").replace(/\s+/g, "");
            if (tx === "重置管理" || /^manage\s*resets?$/i.test(tx)) { manage = true; break; }
          }
        }
        return JSON.stringify({ entries: entries, glm: glm, manage: manage, available: available });
      } catch (e) { return JSON.stringify({ entries: [], glm: { count: 0, scopes: [] }, manage: false }); }
    })()
    """;

    /// <summary>点开「重置管理」按钮（取最后一个精确匹配的叶子元素，父容器通常先出现）。</summary>
    private const string BonusOpenManageScript = """
    (function () {
      try {
        var cands = document.querySelectorAll("button, [role=button], a, span, div");
        var target = null;
        for (var i = 0; i < cands.length; i++) {
          var tx = (cands[i].innerText || "").replace(/\s+/g, "");
          if (tx === "重置管理" || /^manage\s*resets?$/i.test(tx)) target = cands[i];
        }
        if (!target) return "";
        target.click();
        return "opened";
      } catch (e) { return ""; }
    })()
    """;

    /// <summary>弹层扫描：「周额度 … 1次重置 … 有效期至 2026-10-01 23:59:59」。
    /// 「次重置」之间不允许有空格，避免吃到页面直显的「1次 未使用」。</summary>
    private const string BonusDialogScanScript = """
    (function () {
      try {
        var t = (document.body && document.body.innerText) || "";
        var entries = [];
        var m;
        var re = /(周额度|MCP\s*每月额度|5\s*(?:小时|h)\s*额度|月额度)[\s\S]{0,120}?(\d+)\s*次重置[\s\S]{0,160}?有效期至\s*(\d{4}[-/]\d{1,2}[-/]\d{1,2}(?:\s+\d{1,2}[:：]\d{2}(?:[:：]\d{2})?)?)/g;
        while ((m = re.exec(t)) !== null && entries.length < 10) {
          entries.push({ scope: m[1].replace(/\s+/g, ""), count: parseInt(m[2], 10), expire: m[3] });
        }
        // 无范围标签的兜底：「N次重置 … 有效期至 …」
        if (!entries.length) {
          var re2 = /(\d+)\s*次重置[\s\S]{0,160}?有效期至\s*(\d{4}[-/]\d{1,2}[-/]\d{1,2}(?:\s+\d{1,2}[:：]\d{2}(?:[:：]\d{2})?)?)/g;
          while ((m = re2.exec(t)) !== null && entries.length < 10) {
            entries.push({ scope: "", count: parseInt(m[1], 10), expire: m[2] });
          }
        }
        return JSON.stringify({ entries: entries });
      } catch (e) { return JSON.stringify({ entries: [] }); }
    })()
    """;

    /// <summary>关闭弹层：Escape → 常见关闭按钮 → 弹层容器内的 × 文本按钮（避免误点页面其他 X）。</summary>
    private const string BonusCloseDialogScript = """
    (function () {
      try {
        try { document.body.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", keyCode: 27, which: 27, bubbles: true })); } catch (e) {}
        var sels = ["[aria-label='Close']", "[aria-label='关闭']", ".close",
          "[class*=modal] [class*=close]", "[class*=Modal] [class*=Close]",
          "[class*=dialog] [class*=close]", "[class*=Dialog] [class*=Close]"];
        for (var s = 0; s < sels.length; s++) {
          var els = document.querySelectorAll(sels[s]);
          for (var i = 0; i < els.length; i++) {
            if (els[i].offsetParent !== null) { els[i].click(); return "closed"; }
          }
        }
        var all = document.querySelectorAll("button, [role=button], span, div, i");
        for (var j = 0; j < all.length; j++) {
          var tx = (all[j].innerText || "").replace(/\s+/g, "");
          if (tx !== "×" && tx !== "✕") continue;
          if (all[j].offsetParent === null) continue;
          var p = all[j], inDialog = false;
          while (p) {
            if (/modal|dialog|popup|overlay/i.test(String(p.className || ""))) { inDialog = true; break; }
            p = p.parentElement;
          }
          if (inDialog) { all[j].click(); return "closed"; }
        }
        return "";
      } catch (e) { return ""; }
    })()
    """;

    /// <summary>扫描赠送的用量重置次数。Codex 页面直接列出每条重置与到期时间；
    /// 智谱只显示次数，到期时间在「重置管理」弹层里——有待补到期时间的条目时点开扫完再关闭。
    /// 全部 best-effort：任何失败都不影响配额主结果。</summary>
    internal async Task ScanBonusResetsAsync(CoreWebView2 wv, ServiceScrapeResult result, CancellationToken ct)
    {
        try
        {
            var now = DateTime.Now;
            var deadline = now + TimeSpan.FromSeconds(Math.Max(2, result.Service.ExtraWaitSeconds));
            List<BonusReset> entries;
            bool hasManage;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                string payload = await EvalStringAsync(wv, BonusPageScanScript);
                entries = ParseBonusPayload(payload, now, out hasManage);
                int available = -1;
                using (var doc = JsonDocument.Parse(payload))
                {
                    if (doc.RootElement.TryGetProperty("available", out var a) && a.TryGetInt32(out int n))
                        available = n;
                }
                // Quotas can appear before the reset list. A confirmed zero is ready immediately.
                if (available == 0 || (entries.Count > 0 && (available < 0 || entries.Sum(r => r.Count) >= available)) ||
                    DateTime.Now >= deadline) break;
                await Task.Delay(500, ct);
            }
            if (hasManage && entries.Any(r => r.ExpireAt == null))
            {
                if (await EvalStringAsync(wv, BonusOpenManageScript) == "opened")
                {
                    await Task.Delay(800, ct);
                    var dialog = ParseBonusPayload(await EvalStringAsync(wv, BonusDialogScanScript), now, out _);
                    entries = MergeBonusResets(entries, dialog);
                    try { await EvalRawAsync(wv, BonusCloseDialogScript); }
                    catch { /* 弹层关闭失败不影响结果，下次导航自然消失 */ }
                }
            }
            result.BonusResets = entries;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 赠送重置为附加信息，任何失败都不影响配额主结果
        }
    }

    /// <summary>解析赠送重置扫描脚本的返回（entries: scope/count/expire；
    /// glm: 页面直显的总次数与范围拆分；manage: 页面上有「重置管理」按钮）。</summary>
    internal static List<BonusReset> ParseBonusPayload(string payload, DateTime now, out bool hasManageButton)
    {
        hasManageButton = false;
        var list = new List<BonusReset>();
        if (string.IsNullOrWhiteSpace(payload)) return list;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.TryGetProperty("manage", out var mg) && mg.ValueKind == JsonValueKind.True)
                hasManageButton = true;
            if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
                foreach (var e in entries.EnumerateArray())
                {
                    if (ReadBonusEntry(e, now) is { } item) list.Add(item);
                }
            if (root.TryGetProperty("glm", out var glm) && glm.ValueKind == JsonValueKind.Object)
            {
                var scopes = new List<BonusReset>();
                if (glm.TryGetProperty("scopes", out var sc) && sc.ValueKind == JsonValueKind.Array)
                    foreach (var e in sc.EnumerateArray())
                    {
                        if (ReadBonusEntry(e, now) is { } item) scopes.Add(item);
                    }
                int total = glm.TryGetProperty("count", out var c) && c.TryGetInt32(out int n) ? n : 0;
                var usable = scopes.Where(s => s.Count > 0).ToList();
                if (usable.Count > 0) list.AddRange(usable);
                else if (total > 0) list.Add(new BonusReset { Count = total });
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // 脚本返回损坏时按「无赠送重置」处理
        }
        return list;
    }

    private static BonusReset? ReadBonusEntry(JsonElement e, DateTime now)
    {
        string scope = e.TryGetProperty("scope", out var s) && s.ValueKind == JsonValueKind.String
            ? s.GetString() ?? "" : "";
        int count = e.TryGetProperty("count", out var c) && c.TryGetInt32(out int n) ? n : 1;
        if (count <= 0) return null;
        string? expireRaw = e.TryGetProperty("expire", out var x) && x.ValueKind == JsonValueKind.String
            ? x.GetString() : null;
        // A date-only grant is still usable on its expiry date. Preserve that precision rather
        // than interpreting midnight as expired (or rolling today's grant into the next year).
        bool dateOnly = !string.IsNullOrWhiteSpace(expireRaw) && !Regex.IsMatch(expireRaw, @"\d{1,2}[:：]\d{2}");
        var expire = string.IsNullOrWhiteSpace(expireRaw) ? null : ResetTimeParser.Parse(expireRaw, dateOnly ? now.Date : now);
        if (dateOnly && expire.HasValue) expire = expire.Value.Date.AddDays(1).AddTicks(-1);
        return new BonusReset
        {
            Scope = scope,
            Count = count,
            ExpireAt = expire.HasValue ? new DateTimeOffset(expire.Value) : null,
            RawText = string.IsNullOrWhiteSpace(expireRaw) ? null : expireRaw,
        };
    }

    /// <summary>把弹层扫到的到期时间并回页面直显的条目（按范围标签匹配）；弹层独有的条目直接追加。</summary>
    internal static List<BonusReset> MergeBonusResets(
        IReadOnlyList<BonusReset> baseEntries, IReadOnlyList<BonusReset> dialogEntries)
    {
        if (dialogEntries.Count == 0) return new List<BonusReset>(baseEntries);
        static string Norm(string s) => s.Replace(" ", "").ToLowerInvariant();
        var merged = new List<BonusReset>(baseEntries);
        foreach (var d in dialogEntries)
        {
            var existing = merged.FirstOrDefault(r => Norm(r.Scope) == Norm(d.Scope) && r.ExpireAt == null);
            if (existing != null)
            {
                existing.Count = Math.Max(existing.Count, d.Count);
                existing.ExpireAt ??= d.ExpireAt;
                existing.RawText ??= d.RawText;
            }
            else
            {
                merged.Add(d);
            }
        }
        return merged;
    }

    /// <summary>收集页面里 JS 读不到内容的 iframe 地址（跨域 iframe，配额内容可能在其中）。</summary>
    private async Task<IReadOnlyList<string>> GetUnreadableFrameSrcsAsync(CoreWebView2 wv)
    {
        const string js = """
        (function () {
          try {
            var srcs = [];
            (function walk(doc) {
              var frames = doc.querySelectorAll("iframe");
              for (var i = 0; i < frames.length; i++) {
                var cd = null;
                try { cd = frames[i].contentDocument; } catch (e) {}
                if (cd) { walk(cd); continue; }
                var s = "";
                try { s = frames[i].src || ""; } catch (e) {}
                if (s.indexOf("http") === 0 && srcs.indexOf(s) < 0) srcs.push(s);
              }
            })(document);
            return JSON.stringify(srcs.slice(0, 5));
          } catch (e) { return "[]"; }
        })()
        """;
        try
        {
            var json = await EvalStringAsync(wv, js);
            return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    private async Task<RuleResult> ScrapeRuleAsync(CoreWebView2 wv, ServiceConfig service, QuotaRule rule)
    {
        // 选择器留空 = 自动定位模式：用「标签」文字在页面上找到锚点，
        // 再向上找第一个匹配正则的容器，在容器内取数值和重置时间。
        RuleResult result;
        if (string.IsNullOrWhiteSpace(rule.Selector))
        {
            var others = service.Rules
                .Where(r => !ReferenceEquals(r, rule))
                .Select(r => string.IsNullOrWhiteSpace(r.MatchText) ? r.Label : r.MatchText!)
                .ToList();
            result = await ScrapeRuleAutoAsync(wv, rule, others);
        }
        else
        {
            result = await ScrapeRuleBySelectorAsync(wv, rule);
        }

        ApplyFiveHourIdleDetail(rule, result);
        return result;
    }

    /// <summary>5 小时滚动窗口在首次调用前通常没有可显示的重置时间。
    /// 只在用量为零且页面没有任何重置信息时补充空闲提示；已有倒计时或已有用量时不覆盖。</summary>
    internal static void ApplyFiveHourIdleDetail(QuotaRule rule, RuleResult result)
    {
        if (result.Error != null || result.Percent is not { } percent || percent != 0 ||
            result.ResetAt != null || !string.IsNullOrWhiteSpace(result.ResetText))
            return;

        bool isFiveHour = PaceBaseline.WindowHours(rule.Label) == 5 ||
            (rule.MatchText?.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(alias => PaceBaseline.WindowHours(alias) == 5) ?? false);
        if (!isFiveHour) return;

        string idle = I18n.T("session_timer_starts_on_first_use");
        if (string.Equals(result.Detail, idle, StringComparison.Ordinal)) return;
        result.Detail = string.IsNullOrWhiteSpace(result.Detail)
            ? idle
            : $"{result.Detail} · {idle}";
    }

    /// <summary>自动定位模式：标签即页面上的文字（如「每周使用额度」），无需 CSS 知识。
    /// otherAnchors = 其他规则的锚点，用于拒绝混入兄弟配额的共享祖先容器。</summary>
    private async Task<RuleResult> ScrapeRuleAutoAsync(CoreWebView2 wv, QuotaRule rule,
        System.Collections.Generic.IReadOnlyList<string> otherAnchors)
    {
        var rr = new RuleResult { Label = rule.Label };
        var resetPat = string.IsNullOrWhiteSpace(rule.ResetPattern)
            ? QuotaRule.DefaultResetPattern
            : rule.ResetPattern;
        string payload;
        try
        {
            payload = await EvalStringAsync(wv, BuildAutoExtractScript(rule, resetPat, otherAnchors));
        }
        catch (Exception ex)
        {
            rr.Error = I18n.T("script_failed", ex.Message);
            return rr;
        }
        ParseRulePayload(rr, rule, payload, out string? reset);
        if (rr.Error == null && reset?.Contains("当前时段暂无调用", StringComparison.Ordinal) == true)
        {
            // 火山 Coding Plan 的当前会话从首次调用才开始计时；空会话没有可诚实推算的绝对时间。
            rr.Detail = I18n.T("session_timer_starts_on_first_use");
        }
        else if (rr.Error == null && !string.IsNullOrWhiteSpace(reset))
        {
            rr.ResetText = reset;
            rr.ResetAt = ResetTimeParser.Parse(reset, DateTime.Now);
        }
        return rr;
    }

    /// <summary>自动定位提取脚本：锚点定位 → 容器内取「字号最大的匹配元素」→ 同区域找重置时间。
    /// 返回 { ok, groups, text, reset, quality }；quality 供等待轮询判断真实数值是否已渲染。</summary>
    internal static string BuildAutoExtractScript(QuotaRule rule, string resetPat,
        System.Collections.Generic.IReadOnlyList<string> otherAnchors) => $$"""
        (function () {
          try {
            var labels = {{JsString(string.IsNullOrWhiteSpace(rule.MatchText) ? rule.Label : rule.MatchText)}}
              .split("|")
              .map(function (s) { return s.replace(/\s+/g, ""); })
              .filter(function (s) { return s.length > 0; });
            var others = {{JsonSerializer.Serialize(otherAnchors)}}
              .join("|").split("|")
              .map(function (s) { return s.replace(/\s+/g, ""); })
              .filter(function (s) { return s.length > 0; });
            if (!labels.length) return JSON.stringify({ ok:false, err:"labels_empty" });
            var re = new RegExp({{JsString(rule.Pattern)}}, "i");
            // 文档收集：主文档 + 同源 iframe + 所有开放的 shadow root
            // （ChatGPT 设置页改版后使用 shadow DOM，querySelectorAll 默认穿不透）
            function collectDocs(root) {
              var docs = [root];
              for (var di = 0; di < docs.length; di++) {
                var frames = docs[di].querySelectorAll("iframe");
                for (var fi = 0; fi < frames.length; fi++) {
                  try { var cd = frames[fi].contentDocument; if (cd) docs.push(cd); } catch (e) {}
                }
                var els = docs[di].querySelectorAll("*");
                for (var si = 0; si < els.length; si++) {
                  if (els[si].shadowRoot) docs.push(els[si].shadowRoot);
                }
              }
              return docs;
            }
            // 向上找父元素，可跨越 shadow root 边界（shadow 内元素的 parentElement 为 null）
            function parentOf(el) {
              if (!el) return null;
              if (el.parentElement) return el.parentElement;
              try { var r = el.getRootNode && el.getRootNode(); if (r && r.host) return r.host; } catch (e) {}
              return null;
            }
            var docs = collectDocs(document);
            // 1) 找包含任一定位文本的最内层元素作为锚点
            var anchor = null, anchorLen = 1e15;
            for (var d0 = 0; d0 < docs.length; d0++) {
              var all = docs[d0].querySelectorAll("*");
              for (var i = 0; i < all.length; i++) {
                var t = (all[i].innerText || "").replace(/\s+/g, "");
                if (!t) continue;
                var hit = false;
                for (var j = 0; j < labels.length; j++) { if (t.indexOf(labels[j]) >= 0) { hit = true; break; } }
                if (!hit) continue;
                if (t.length < anchorLen) { anchor = all[i]; anchorLen = t.length; }
              }
            }
            if (!anchor) return JSON.stringify({ ok:false, err:"anchor_not_found", arg:labels.join(" / ") });
            // 2) 从锚点向上找第一个匹配正则的容器（最多 12 层，改版后的页面 DOM 更深）
            var node = anchor, text = "", container = null;
            for (var d = 0; d <= 12 && node; d++) {
              text = (node.innerText || "").trim();
              if (re.test(text)) { container = node; break; }
              node = parentOf(node);
            }
            if (!container) return JSON.stringify({ ok:false, err:"no_match", arg:labels.join(" / "), text:(anchor.innerText||"").substring(0,600) });
            // 3) 容器内可能有多个数字（如进度条轴刻度 0% 50% 90% 100% 先于真实数值渲染），
            //    取「自身文本匹配正则且字号最大」的元素；无元素级匹配则回退容器整体匹配
            var m = null, bestSize = -1, bestLen = 1e15, matchCount = 0, bestText = "";
            var els = container.querySelectorAll("*");
            for (var i = 0; i < els.length; i++) {
              var et = (els[i].innerText || "").trim();
              if (!et || et.length > 60) continue;
              var mm = et.match(re);
              if (!mm) continue;
              matchCount++;
              var fs = 0;
              try { fs = parseFloat(getComputedStyle(els[i]).fontSize) || 0; } catch (e) {}
              if (fs > bestSize || (fs === bestSize && et.length < bestLen)) { m = mm; bestSize = fs; bestLen = et.length; bestText = et; }
            }
            if (!m) m = text.match(re);
            if (!m) return JSON.stringify({ ok:false, err:"no_match", arg:labels.join(" / "), text:text.substring(0,600) });
            // 质量标记：唯一匹配，或最佳匹配是大字号（真实数值）；用于等待轮询判断数据是否已渲染
            var quality = (matchCount <= 1) || (bestSize >= 16);
            var g = [];
            for (var i = 1; i < m.length; i++) g.push(m[i] == null ? "" : m[i]);
            // 4) 重置时间：先在数值容器内匹配；没有则向上再找 4 层
            //    （有的页面重置时间在更大的区块里，如「总用量」的重置日期在区块右侧）。
            //    但祖先里若混入其他配额的标签（共享容器），拒绝接受——
            //    否则 0% 用量时会把兄弟配额的重置日期抓过来（智谱/阿里 5 小时行的教训）
            var reset = "";
            var rre = new RegExp({{JsString(resetPat)}}, "i");
            var rnode = container, rfound = false;
            for (var d2 = 0; d2 <= 4 && rnode && !rfound; d2++) {
              var rt = (rnode.innerText || "").trim();
              if (d2 > 0) {
                var rtFlat = rt.replace(/\s+/g, "");
                var blocked = false;
                for (var oi = 0; oi < others.length; oi++) {
                  if (others[oi] && rtFlat.indexOf(others[oi]) >= 0) { blocked = true; break; }
                }
                if (blocked) break;
              }
              var rm = rt.match(rre);
              if (rm) { reset = (rm.length > 1 && rm[1] ? rm[1] : rm[0]).trim(); rfound = true; break; }
              rnode = parentOf(rnode);
            }
            return JSON.stringify({ ok:true, groups:g, text:text.substring(0,600), mtext:(bestText||"").substring(0,120), reset:reset, quality:quality });
          } catch (e) { return JSON.stringify({ ok:false, err:"script_exception", arg:String(e && e.message || e) }); }
        })()
        """;

    /// <summary>等待轮询用：跑一次自动定位提取，要求成功且质量达标（真实数值已渲染）。</summary>
    private async Task<bool> PollQualityAsync(CoreWebView2 wv, QuotaRule rule)
    {
        var resetPat = string.IsNullOrWhiteSpace(rule.ResetPattern)
            ? QuotaRule.DefaultResetPattern
            : rule.ResetPattern;
        try
        {
            var payload = await EvalStringAsync(wv, BuildAutoExtractScript(rule, resetPat,
                System.Array.Empty<string>()));
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean()) return false;
            return !root.TryGetProperty("quality", out var q) || q.GetBoolean();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>选择器模式：只在该 CSS 选择器匹配的元素内查找（高级用法）。</summary>
    private async Task<RuleResult> ScrapeRuleBySelectorAsync(CoreWebView2 wv, QuotaRule rule)
    {
        var rr = new RuleResult { Label = rule.Label };
        var selectorJs = JsString(rule.Selector);
        string script = $$"""
        (function () {
          try {
            var el = document.querySelector({{selectorJs}});
            if (!el) return JSON.stringify({ ok:false, err:"selector_no_match" });
            var text = (el.innerText || el.textContent || "");
            var m = text.match(new RegExp({{JsString(rule.Pattern)}}, "i"));
            if (!m) return JSON.stringify({ ok:false, err:"regex_no_match", text:text.substring(0,600) });
            var g = [];
            for (var i = 1; i < m.length; i++) g.push(m[i] == null ? "" : m[i]);
            return JSON.stringify({ ok:true, groups:g, text:text.substring(0,600) });
          } catch (e) { return JSON.stringify({ ok:false, err:"script_exception", arg:String(e && e.message || e) }); }
        })()
        """;

        string payload;
        try
        {
            payload = await EvalStringAsync(wv, script);
        }
        catch (Exception ex)
        {
            rr.Error = I18n.T("script_failed", ex.Message);
            return rr;
        }

        ParseRulePayload(rr, rule, payload, out _);
        if (rr.Error != null) return rr;

        // 可选：抓取重置时间文本（只展示原文）
        if (!string.IsNullOrWhiteSpace(rule.ResetSelector) || !string.IsNullOrWhiteSpace(rule.ResetPattern))
        {
            rr.ResetText = await ScrapeResetAsync(wv, rule);
            rr.ResetAt = ResetTimeParser.Parse(rr.ResetText, DateTime.Now);
        }
        return rr;
    }

    /// <summary>把 JS 返回的错误码映射为本地化文案（旧版中文原文则原样透传）。</summary>
    private static string MapJsError(string code, string? arg) => code switch
    {
        "labels_empty" => I18n.T("js_labels_empty"),
        "anchor_not_found" => I18n.T("js_anchor_not_found", arg ?? ""),
        "no_match" => I18n.T("js_no_match", arg ?? ""),
        "selector_no_match" => I18n.T("js_selector_no_match"),
        "regex_no_match" => I18n.T("js_regex_no_match"),
        "script_exception" => I18n.T("js_script_exception", arg ?? ""),
        _ => code,
    };

    /// <summary>解析两种模式共用的 JS 返回（ok/groups/text/mtext/reset），算出百分比与明细。</summary>
    internal static void ParseRulePayload(RuleResult rr, QuotaRule rule, string payload, out string? reset)
    {
        reset = null;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.TryGetProperty("text", out var t)) rr.RawText = t.GetString();
            string? mtext = root.TryGetProperty("mtext", out var mt) ? mt.GetString() : null;
            if (root.TryGetProperty("reset", out var rs)) reset = rs.GetString();
            if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            {
                rr.Error = root.TryGetProperty("err", out var err)
                    ? MapJsError(err.GetString() ?? "", root.TryGetProperty("arg", out var a) ? a.GetString() : null)
                    : I18n.T("unknown_error");
                return;
            }

            var groups = new List<string>();
            foreach (var g in root.GetProperty("groups").EnumerateArray())
                groups.Add(g.GetString() ?? "");

            if (rule.Type == QuotaRule.TypeFraction)
            {
                if (groups.Count < 2)
                {
                    rr.Error = I18n.T("fraction_needs_two_groups");
                    return;
                }
                if (!TryNum(groups[0], out double a) || !TryNum(groups[1], out double b) || b <= 0)
                {
                    rr.Error = I18n.T("fraction_parse_failed", groups[0], groups[1]);
                    return;
                }
                rr.Percent = a / b * 100.0;
                rr.Detail = $"{groups[0]} / {groups[1]}";
            }
            else
            {
                if (groups.Count < 1 || !TryNum(groups[0], out double p))
                {
                    rr.Error = I18n.T("percent_parse_failed", groups.Count > 0 ? groups[0] : I18n.T("no_capture_group"));
                    return;
                }
                // 页面写明「剩余」（25% left / 剩余 73%）时自动换算为已用；与手动 Invert 只做一次换算
                bool remaining = rule.Invert || LooksLikeRemainingPercent(mtext, rr.RawText, p);
                rr.Percent = remaining ? 100 - p : p;
            }
        }
        catch (Exception ex)
        {
            rr.Error = I18n.T("parse_failed", ex.Message);
        }
    }

    private static async Task<string?> ScrapeResetAsync(CoreWebView2 wv, QuotaRule rule)
    {
        var selectorJs = string.IsNullOrWhiteSpace(rule.ResetSelector) ? "null" : JsString(rule.ResetSelector);
        var patternJs = string.IsNullOrWhiteSpace(rule.ResetPattern) ? "null" : JsString(rule.ResetPattern);
        string script = $$"""
        (function () {
          try {
            var sel = {{selectorJs}};
            var el = sel ? document.querySelector(sel) : document.body;
            if (!el) return "";
            var text = (el.innerText || el.textContent || "").trim();
            var pat = {{patternJs}};
            if (!pat) return text.substring(0,100);
            var m = text.match(new RegExp(pat, "i"));
            if (!m) return "";
            return (m.length > 1 && m[1] ? m[1] : m[0]).trim();
          } catch (e) { return ""; }
        })()
        """;
        try
        {
            var s = await EvalStringAsync(wv, script);
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
        catch
        {
            return null;
        }
    }

    // ExecuteScriptAsync 返回 JSON 编码结果：脚本的字符串返回值会被再包一层引号
    private static async Task<string> EvalStringAsync(CoreWebView2 wv, string script)
    {
        var raw = await EvalRawAsync(wv, script);
        if (string.IsNullOrEmpty(raw) || raw == "null") return "";
        try { return JsonSerializer.Deserialize<string>(raw) ?? raw; }
        catch { return raw; }
    }

    private static async Task<string> EvalRawAsync(CoreWebView2 wv, string script) =>
        await wv.ExecuteScriptAsync(script);

    /// <summary>把 C# 字符串转义为 JS 字符串字面量（JSON 序列化恰好兼容）。</summary>
    private static string JsString(string? s) => JsonSerializer.Serialize(s ?? "");

    private static bool TryNum(string s, out double value) =>
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value);

    /// <summary>「剩余/left/remaining/available」紧邻百分比字样（ChatGPT 2026-09 起 Usage 页显示「25% left」）。
    /// 只认与解析出的数值相同的那个数字；关键词前若是时间单位（如「3 hours left」）则视为重置倒计时而非剩余语义。</summary>
    private static readonly Regex RemainingPercentRegex = new(
        @"(?<!(?:hours?|days?|minutes?|mins?|seconds?|secs?|weeks?|months?|hrs?)\s*)" +
        @"(?:剩[余餘]|left|remaining|avail(?:able)?)\s*[：:]?\s*(\d+(?:\.\d+)?)\s*[%％]" +
        @"|(\d+(?:\.\d+)?)\s*[%％]\s*(?:剩[余餘]|left|remaining|avail(?:able)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>判断页面数值是否为「剩余」百分比。closest = 数值所在元素的文本（自动定位模式），
    /// broader = 容器整体文本（选择器模式 / 元素级匹配回退时使用）。有 closest 只看 closest——
    /// 容器文本可能混入重置倒计时等其他文案；fraction 类型不适用。</summary>
    internal static bool LooksLikeRemainingPercent(string? closest, string? broader, double percent)
    {
        var source = !string.IsNullOrEmpty(closest) ? closest : broader;
        if (string.IsNullOrEmpty(source)) return false;
        foreach (Match m in RemainingPercentRegex.Matches(source))
        {
            var g = m.Groups[1].Success ? m.Groups[1] : m.Groups[2];
            if (TryNum(g.Value, out double n) && Math.Abs(n - percent) < 0.001) return true;
        }
        return false;
    }
}
