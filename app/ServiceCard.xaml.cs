using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AIQuotaMonitor;

/// <summary>单个服务的配额卡片：正常 / 需要登录 / 抓取失败三种状态。</summary>
public partial class ServiceCard : UserControl
{
    private static readonly Color WarnColor = (Color)ColorConverter.ConvertFromString("#E0A050");
    private static readonly Color DangerColor = (Color)ColorConverter.ConvertFromString("#E5534B");
    private static readonly Color CreditsColor = (Color)ColorConverter.ConvertFromString("#3FB950");
    internal const string CreditHistoryMarker = "\0credit-history";

    public event Action<ServiceConfig>? RequestLogin;
    public event Action<ServiceConfig>? RequestViewPage;
    public event Action<ServiceConfig>? RequestRefresh;
    public event Action<ServiceConfig>? RequestPauseToggle;
    private ServiceConfig? _service;
    private bool _paused;
    private bool _busy;
    /// <summary>当前主题（Bind 时按配置解析；未 Bind 前用默认 azure，仅影响圆点）。</summary>
    private ResolvedTheme _theme = ColorTheme.Resolve(new AppConfig());

    public ServiceCard()
    {
        InitializeComponent();
        ApplyTexts();
    }

    /// <summary>按当前语言刷新卡片上的固定文案（构造时与语言切换重建时调用）。</summary>
    public void ApplyTexts()
    {
        HeaderPanel.ToolTip = I18n.T("drag_reorder_tip");
        CardRefreshButton.ToolTip = I18n.T("refresh_this_service");
        CardLoginButton.ToolTip = I18n.T("go_login");
        System.Windows.Automation.AutomationProperties.SetName(CardLoginButton, I18n.T("go_login"));
        PausedBadge.Text = I18n.T("paused_badge");
        FreePlanBadgeText.Text = I18n.T("free_plan_badge");
        FreePlanBadge.ToolTip = I18n.T("free_plan_tip");
        System.Windows.Automation.AutomationProperties.SetName(FreePlanBadge, I18n.T("free_plan_tip"));
        CardPauseButton.ToolTip = I18n.T(_paused ? "resume_this_service" : "pause_this_service");
        NeedLoginText.Text = I18n.T("need_login_hint");
        NeedLoginButton.Content = I18n.T("go_login");
        ErrorLoginButton.Content = I18n.T("go_login");
        ErrorViewButton.Content = I18n.T("view_page");
    }

    /// <summary>刷新进行中禁用本卡刷新按钮（由主窗口统一控制）。</summary>
    public void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateButtons();
    }

    /// <summary>暂停状态：置灰卡片、显示「已暂停」徽标、刷新按钮禁用、暂停按钮变为 ▶。</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        CardRoot.Opacity = paused ? 0.55 : 1.0;
        PausedBadge.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        CardPauseButton.Content = paused ? "\uE768" : "\uE769";
        CardPauseButton.ToolTip = I18n.T(paused ? "resume_this_service" : "pause_this_service");
        UpdateButtons();
    }

    private void UpdateButtons() => CardRefreshButton.IsEnabled = !_busy && !_paused;

    /// <summary>拖拽时本体留在槽位变暗（0.35）；结束后按暂停状态恢复。</summary>
    public void SetDragDim(bool on) => CardRoot.Opacity = on ? 0.35 : (_paused ? 0.55 : 1.0);

    private void CardRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_service != null) RequestRefresh?.Invoke(_service);
    }

    private void CardPause_Click(object sender, RoutedEventArgs e)
    {
        if (_service != null) RequestPauseToggle?.Invoke(_service);
    }

    // ---------- 拖拽排序（Alt+拖拽，实时重排动画由主窗口协调） ----------

    /// <summary>Alt+拖拽开始（参数：按下点相对卡片左上角的偏移）。</summary>
    public event Action<ServiceCard, System.Windows.Point>? AltDragStarted;

    private System.Windows.Point? _dragStart;

    private void Header_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // 仅 Alt+拖拽触发排序；点在按钮上不触发
        if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Alt) == 0) return;
        if (Ui.IsOnButton(e.OriginalSource as DependencyObject)) return;
        _dragStart = e.GetPosition(this);
        e.Handled = true; // 阻止冒泡到主窗口的窗口拖动（DragMove）
    }

    private void Header_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragStart is not { } start) return;
        if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
        {
            _dragStart = null;
            return;
        }
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - start.X) < 5 && Math.Abs(pos.Y - start.Y) < 5) return;
        _dragStart = null;
        AltDragStarted?.Invoke(this, start);
    }

    /// <summary>Ctrl+点击服务名：用系统默认浏览器打开该服务的用量页面，方便手动核对官方数据。</summary>
    private void Name_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == 0) return;
        if (_service == null || string.IsNullOrWhiteSpace(_service.Url)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_service.Url)
            {
                UseShellExecute = true,
            });
        }
        catch { /* 无默认浏览器等场景静默忽略 */ }
    }

    /// <summary>按住 Ctrl 且鼠标悬停在服务名上时才显示链接样式（下划线 + 手型光标）。</summary>
    private bool _ctrlHeld;
    private bool _nameHover;

    private void Name_HoverEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _nameHover = true;
        // 悬停时直接读修饰键状态，窗口无键盘焦点时也能正确提示
        _ctrlHeld = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0;
        UpdateNameHint();
    }

    private void Name_HoverLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _nameHover = false;
        UpdateNameHint();
    }

    /// <summary>主窗口监听修饰键统一调用（窗口有焦点时，先悬停后按 Ctrl 也能生效）。</summary>
    public void SetCtrlHint(bool ctrl)
    {
        _ctrlHeld = ctrl;
        UpdateNameHint();
    }

    private void UpdateNameHint()
    {
        bool link = _ctrlHeld && _nameHover;
        NameText.Cursor = link ? System.Windows.Input.Cursors.Hand : null;
        NameText.TextDecorations = link ? System.Windows.TextDecorations.Underline : null;
    }

    public void BindLoading(ServiceConfig service)
    {
        _service = service;
        SetHeader(service);
        RowsPanel.Children.Clear();
        NeedLoginPanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;
        BonusText.Visibility = Visibility.Collapsed;
        FreePlanBadge.Visibility = Visibility.Collapsed;
        RefreshTimeText.Visibility = Visibility.Collapsed;
        RowsPanel.Children.Add(new TextBlock
        {
            Text = I18n.T("loading"),
            Foreground = Ui.Brush("#8A8A95"),
            FontSize = 11.5,
        });
    }

    public void Bind(ServiceScrapeResult result, AppConfig cfg, IReadOnlyList<CreditDailyUsage>? creditHistoryOverride = null)
    {
        var svc = result.Service;
        _service = svc;
        _theme = ColorTheme.Resolve(cfg);
        SetHeader(svc);
        BindPlanBadge(svc, result.Subscription);
        BindSubscription(result.Subscription);
        BindBonusResets(result.BonusResets, cfg);
        // 最后刷新时间：今天只显示时分，跨天带日期（强迫症友好）
        var t = result.Time.LocalDateTime;
        RefreshTimeText.Text = t.Date == DateTime.Today ? t.ToString("HH:mm") : t.ToString("MM-dd HH:mm");
        RefreshTimeText.ToolTip = I18n.T("last_refresh_tip", t.ToString("yyyy-MM-dd HH:mm:ss"));
        RefreshTimeText.Visibility = Visibility.Visible;
        RowsPanel.Children.Clear();
        NeedLoginPanel.Visibility = result.Status == ScrapeStatus.NeedLogin ? Visibility.Visible : Visibility.Collapsed;
        ErrorPanel.Visibility = result.Status == ScrapeStatus.Error ? Visibility.Visible : Visibility.Collapsed;

        if (result.Status == ScrapeStatus.NeedLogin) return;

        if (result.Status == ScrapeStatus.Error)
        {
            string msg = result.ErrorMessage ?? I18n.T("unknown_error");
            ErrorText.Text = msg.Length > 90 ? msg[..90] + "…" : msg;
            ErrorText.ToolTip = msg;
            // 未登录 → 引导登录；已登录但页面结构变了 → 给「查看页面」入口核对实际内容
            ErrorLoginButton.Visibility = result.SuggestLogin ? Visibility.Visible : Visibility.Collapsed;
            ErrorViewButton.Visibility = result.SuggestLogin ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        if (result.Rules.Count == 0)
        {
            RowsPanel.Children.Add(new TextBlock
            {
                Text = I18n.T("no_rules_configured"),
                Foreground = Ui.Brush("#8A8A95"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }
        if (result.StaleError != null || result.StaleFromDisk)
            RowsPanel.Children.Add(BuildStaleWarning(result));
        var creditDays = creditHistoryOverride ??
            (svc.Id != null ? CreditHistoryStore.QueryDaily(svc.Id) : Array.Empty<CreditDailyUsage>());
        bool creditsAdded = false;
        foreach (var rule in result.Rules)
        {
            RowsPanel.Children.Add(WireRowClick(BuildRow(rule, _theme, cfg, result.Subscription?.ExpireAt?.LocalDateTime), rule.Label));
            if (!creditsAdded && result.Credits != null && PaceBaseline.WindowHours(rule.Label) == 7 * 24)
            {
                RowsPanel.Children.Add(BuildCreditsRow(result.Credits, svc.CreditsLimit, creditDays));
                creditsAdded = true;
            }
        }
        if (!creditsAdded && result.Credits != null)
            RowsPanel.Children.Add(BuildCreditsRow(result.Credits, svc.CreditsLimit, creditDays));
    }

    /// <summary>陈旧数据警告行：刷新失败显示「刷新失败——显示 HH:mm 的数据」（tooltip 完整错误）；
    /// 启动恢复显示「上次会话数据」；怀疑未登录时附「去登录」按钮，不掩盖重新登录的行动。</summary>
    private FrameworkElement BuildStaleWarning(ServiceScrapeResult result)
    {
        var t = result.Time.LocalDateTime;
        string timeText = t.Date == DateTime.Today ? t.ToString("HH:mm") : t.ToString("MM-dd HH:mm");
        var text = new TextBlock
        {
            Foreground = new SolidColorBrush(WarnColor),
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            ToolTip = result.StaleError != null
                ? I18n.T("stale_error_tip", result.StaleError)
                : I18n.T("stale_disk_tip"),
        };
        // Fluent 警告图标（Segoe Fluent Icons Warning），与正文分 Run 混排
        text.Inlines.Add(new System.Windows.Documents.Run("\uE7BA ") { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") });
        text.Inlines.Add(new System.Windows.Documents.Run(result.StaleError != null
            ? I18n.T("stale_refresh_failed", timeText)
            : I18n.T("stale_from_disk", timeText)));
        if (!result.SuggestLogin) return text;
        var login = new Button
        {
            Content = I18n.T("go_login"),
            Style = (Style)FindResource("AccentButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0),
        };
        login.Click += Login_Click;
        return new StackPanel { Margin = new Thickness(0, 0, 0, 6), Children = { text, login } };
    }

    /// <summary>配额行可点击（点击判定在主窗口：DragMove 后无位移 = 点击）：
    /// Tag 挂规则标签供主窗口命中，Hand 光标 + tooltip 作可见提示。进度条保留自己的 pace tooltip（子级优先）。</summary>
    private FrameworkElement WireRowClick(FrameworkElement row, string ruleLabel)
    {
        row.Tag = ruleLabel;
        row.Cursor = System.Windows.Input.Cursors.Hand;
        row.ToolTip = I18n.T("row_history_tip");
        return row;
    }

    private void SetHeader(ServiceConfig svc)
    {
        Dot.Fill = new SolidColorBrush(_theme.Accent);
        NameText.Text = svc.Name;
        NameText.ToolTip = I18n.T("open_usage_tip");
    }

    private void BindPlanBadge(ServiceConfig service, SubscriptionInfo? subscription)
    {
        bool isFree = ScrapeEngine.IsChatGptUsage(service) &&
            string.Equals(subscription?.PlanName, "ChatGPT Free", StringComparison.OrdinalIgnoreCase);
        FreePlanBadge.Visibility = isFree ? Visibility.Visible : Visibility.Collapsed;
        FreePlanBadge.ToolTip = isFree ? I18n.T("free_plan_tip") : null;
    }

    /// <summary>订阅信息行：「N 天后到期 · 自动续费 开/关」，临近到期变色提醒。</summary>
    private void BindSubscription(SubscriptionInfo? sub)
    {
        SubText.Visibility = Visibility.Collapsed;
        if (sub == null) return;
        var parts = new List<string>();
        Color color = (Color)ColorConverter.ConvertFromString("#8A8A95");
        if (sub.ExpireAt is { } expire)
        {
            int days = (int)Math.Ceiling((expire - DateTime.Now).TotalDays);
            parts.Add(days < 0 ? I18n.T("subscription_expired") : I18n.T("subscription_expires_in_days", days));
            // 到期预警：已过期或剩 ≤1 天橙红（Ahead），剩 ≤5 天黄（Near）
            if (days < 0 || days <= 1) color = _theme.Ahead;
            else if (days <= 5) color = _theme.Near;
        }
        if (sub.AutoRenew is { } auto)
            parts.Add(I18n.T(auto ? "auto_renew_on" : "auto_renew_off"));
        if (parts.Count == 0) return;
        SubText.Text = string.Join(" · ", parts);
        SubText.Foreground = new SolidColorBrush(color);
        SubText.Visibility = Visibility.Visible;
    }

    private void Login_Click(object sender, RoutedEventArgs e)
    {
        if (_service != null) RequestLogin?.Invoke(_service);
    }

    /// <summary>赠送重置行：「赠送重置 N 次 · 最早 10-04 09:57 到期」，tooltip 逐条列出范围与有效期；
    /// 最早到期已进入 24 小时转黄色提醒。已过期的次数不再展示（供应商自动作废）。</summary>
    private void BindBonusResets(IReadOnlyList<BonusReset>? resets, AppConfig cfg)
    {
        BonusText.Visibility = Visibility.Collapsed;
        if (resets == null) return;
        var active = resets.Where(r => r.ExpireAt == null || r.ExpireAt > DateTimeOffset.Now.AddHours(-6)).ToList();
        if (active.Count == 0) return;
        int total = active.Sum(r => Math.Max(1, r.Count));
        var earliest = active.Where(r => r.ExpireAt != null).MinBy(r => r.ExpireAt!.Value);
        string text = I18n.T("bonus_resets_summary", total);
        if (earliest?.ExpireAt is { } exp)
            text += I18n.T("bonus_resets_earliest", FormatBonusExpiry(exp, earliest.RawText, cfg));
        BonusText.Text = text;
        var tip = new System.Text.StringBuilder();
        foreach (var r in active)
        {
            string scope = string.IsNullOrWhiteSpace(r.Scope) ? I18n.T("bonus_scope_generic") : r.Scope;
            string line = I18n.T("bonus_resets_tip_line", scope, r.Count);
            if (r.ExpireAt is { } e2)
                line += I18n.T("bonus_resets_tip_expire", FormatBonusExpiry(e2, r.RawText, cfg));
            tip.AppendLine(line);
        }
        BonusText.ToolTip = tip.ToString().TrimEnd();
        BonusText.Foreground = new SolidColorBrush(
            earliest?.ExpireAt is { } soon && soon - DateTimeOffset.Now < TimeSpan.FromHours(24)
                ? _theme.Near
                : (Color)ColorConverter.ConvertFromString("#8A8A95"));
        BonusText.Visibility = Visibility.Visible;
    }

    /// <summary>有效期展示：统一格式开启时按全局日期格式，否则回退页面原文；非法自定义格式回退默认。</summary>
    internal static string FormatBonusExpiry(DateTimeOffset exp, string? raw, AppConfig cfg)
    {
        // The provider sometimes supplies only a date; do not invent a visible expiry time.
        if (!string.IsNullOrWhiteSpace(raw) && !System.Text.RegularExpressions.Regex.IsMatch(raw, @"\d{1,2}[:：]\d{2}"))
            return raw!;
        if (!cfg.UnifiedDateFormat && !string.IsNullOrWhiteSpace(raw)) return raw!;
        try
        {
            return exp.LocalDateTime.ToString(
                string.IsNullOrWhiteSpace(cfg.DateFormat) ? "MM-dd HH:mm" : cfg.DateFormat,
                System.Globalization.CultureInfo.CurrentCulture);
        }
        catch (FormatException)
        {
            return raw ?? exp.LocalDateTime.ToString("MM-dd HH:mm");
        }
    }

    private void ViewPage_Click(object sender, RoutedEventArgs e)
    {
        if (_service != null) RequestViewPage?.Invoke(_service);
    }

    private static FrameworkElement BuildCreditsRow(CreditBalanceInfo credits, long configuredLimit,
        IReadOnlyList<CreditDailyUsage> history)
    {
        long limit = Math.Max(1, configuredLimit);
        long used = Math.Max(0, limit - credits.Balance);
        double remaining = Math.Clamp(credits.Balance * 100.0 / limit, 0, 100);
        var panel = new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 9),
            Tag = CreditHistoryMarker,
            Cursor = System.Windows.Input.Cursors.Hand,
        };

        var top = new Grid();
        top.Children.Add(new TextBlock
        {
            Text = I18n.T("credits_balance"),
            Foreground = Ui.Brush("#C9C9D1"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });
        top.Children.Add(new TextBlock
        {
            Text = credits.Balance.ToString("N0"),
            Foreground = new SolidColorBrush(CreditsColor),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
        });
        panel.Children.Add(top);

        var grid = new Grid { Height = 7, Margin = new Thickness(0, 5, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(remaining, 0.0001), GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(100 - remaining, 0.0001), GridUnitType.Star) });
        var track = new Border { CornerRadius = new CornerRadius(3.5), Background = Ui.Brush("#1FFFFFFF") };
        Grid.SetColumnSpan(track, 2);
        grid.Children.Add(track);
        grid.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(3.5),
            Background = new SolidColorBrush(CreditsColor),
        });
        panel.Children.Add(grid);

        string auto = credits.AutoReload switch
        {
            true => I18n.T("credits_auto_reload_on"),
            false => I18n.T("credits_auto_reload_off"),
            null => I18n.T("credits_auto_reload_unknown"),
        };
        string usedText = I18n.T("credits_used", used.ToString("N0"));
        var earliest = history.Where(d => d.Credits > 0).OrderBy(d => d.Day).FirstOrDefault();
        panel.Children.Add(new TextBlock
        {
            Text = usedText + " · " + auto,
            Foreground = Ui.Brush("#8A8A95"),
            FontSize = 10.5,
            Margin = new Thickness(0, 3, 0, 0),
        });
        if (earliest != null)
            panel.Children.Add(new TextBlock
            {
                Text = I18n.T("credits_since", earliest.Day.ToString("yyyy-MM-dd")),
                Foreground = Ui.Brush("#8A8A95"),
                FontSize = 10.5,
                Margin = new Thickness(0, 2, 0, 0),
            });
        var tip = new System.Text.StringBuilder(I18n.T("credits_tooltip",
            credits.Balance.ToString("N0"), limit.ToString("N0"),
            credits.FetchedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss")));
        tip.AppendLine().AppendLine().Append(I18n.T("credits_recent_7d"));
        var recent = history.Where(d => d.Credits > 0 && d.Day.Date >= DateTime.Today.AddDays(-6) && d.Day.Date <= DateTime.Today)
            .OrderByDescending(d => d.Day).ToList();
        if (recent.Count == 0) tip.AppendLine().Append(I18n.T("credits_recent_empty"));
        foreach (var day in recent)
            tip.AppendLine().Append(I18n.T("credits_recent_day", day.Day.ToString("yyyy-MM-dd"), day.Credits.ToString("N0")));
        tip.AppendLine().AppendLine().Append(I18n.T("credits_open_history"));
        panel.ToolTip = tip.ToString();
        System.Windows.Automation.AutomationProperties.SetName(panel,
            I18n.T("credits_balance") + " " + credits.Balance.ToString("N0"));
        return panel;
    }

    private static FrameworkElement BuildRow(RuleResult rule, ResolvedTheme theme, AppConfig cfg,
        DateTime? subscriptionExpireAt = null)
    {
        double pct = Math.Clamp(rule.Percent ?? 0, 0, 100);
        // 时间基准：窗口按时间均匀消耗此刻应到的位置（无标签窗口信息或无重置时间时为 null；
        // 订阅到期时间用于识别随账期重置的月度配额，如 Kimi「总使用量」）
        double? elapsed = PaceBaseline.Elapsed(rule.Label, rule.ResetAt, DateTime.Now, subscriptionExpireAt);

        // 状态色：≥90% 告警 > 超出基准 > 接近基准（10 个百分点以内）> 正常；无基准时 ≥60% 视为接近
        Color barColor;
        if (rule.Percent >= 90)
            barColor = theme.Critical;
        else if (elapsed is { } el)
        {
            double usage = pct / 100.0;
            barColor = usage > el ? theme.Ahead : usage >= el - 0.10 ? theme.Near : theme.Normal;
        }
        else
            barColor = rule.Percent >= 60 ? theme.Near : theme.Normal;

        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };

        // 第一行：标签 + 百分比
        var top = new Grid();
        top.Children.Add(new TextBlock
        {
            Text = rule.Label,
            Foreground = Ui.Brush("#C9C9D1"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var pctText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        if (rule.Error != null)
        {
            pctText.Text = "—";
            pctText.Foreground = Ui.Brush("#8A8A95");
        }
        else
        {
            pctText.Text = $"{rule.Percent ?? 0:0.#}%";
            pctText.Foreground = new SolidColorBrush(barColor);
        }
        top.Children.Add(pctText);
        panel.Children.Add(top);

        // 第二行：细进度条（7px 圆角，星号列宽表达填充比例，离屏渲染也能正确布局）
        if (rule.Error == null)
        {
            var grid = new Grid { Height = 7, Margin = new Thickness(0, 5, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(pct, 0.0001), GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(100 - pct, 0.0001), GridUnitType.Star) });
            var track = new Border { CornerRadius = new CornerRadius(3.5), Background = Ui.Brush("#1FFFFFFF") };
            Grid.SetColumnSpan(track, 2);
            var fill = new Border
            {
                CornerRadius = new CornerRadius(3.5),
                Background = new SolidColorBrush(barColor),
            };
            grid.Children.Add(track);
            grid.Children.Add(fill);

            // 时间基准竖线：窗口按时间均匀消耗此刻应到的位置，与实际用量同条对比
            if (cfg.ShowPaceBaseline && elapsed is { } el0 && el0 > 0.001 && el0 < 0.999)
            {
                bool ahead = pct / 100.0 > el0; // 用量跑在时间前面 = 用得偏快
                // 显示位置钳制在 2%~98%，避免贴近两端圆角时看不见（如 19 分钟后重置 → 99.8%）
                double tickPos = Math.Clamp(el0, 0.02, 0.98);
                grid.ToolTip = I18n.T(ahead ? "pace_tooltip_ahead" : "pace_tooltip_behind",
                    el0.ToString("P0"), $"{pct:0.#}%");
                var overlay = new Grid { IsHitTestVisible = false };
                overlay.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(tickPos, GridUnitType.Star) });
                overlay.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - tickPos, GridUnitType.Star) });
                var tick = new Border
                {
                    Width = 3,
                    CornerRadius = new CornerRadius(1),
                    // 超前：红芯白描边（在红色进度条上仍可见）；未超前：白芯深描边
                    Background = ahead
                        ? new SolidColorBrush(DangerColor)
                        : new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
                    BorderBrush = ahead
                        ? new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF))
                        : new SolidColorBrush(Color.FromArgb(0xB3, 0x00, 0x00, 0x00)),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                Grid.SetColumn(tick, 1);
                overlay.Children.Add(tick);
                Grid.SetColumnSpan(overlay, 2);
                grid.Children.Add(overlay);
            }
            panel.Children.Add(grid);
        }
        else
        {
            panel.Children.Add(new TextBlock
            {
                Text = rule.Error,
                Foreground = Ui.Brush("#E5534B"),
                FontSize = 10.5,
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                ToolTip = string.IsNullOrEmpty(rule.RawText) ? rule.Error : rule.Error + "\n\n" + I18n.T("raw_text_header") + "\n" + rule.RawText,
            });
        }

        // 第三行：用量明细 / 重置时间（按全局设置统一格式 / 显示剩余时间）
        string? resetDisplay = ResetTimeParser.Format(
            rule.ResetText, rule.ResetAt, DateTime.Now,
            cfg.UnifiedDateFormat, cfg.DateFormat, cfg.ShowRemainingTime, cfg.RemainingThresholdDays);
        string? small = (rule.Detail, resetDisplay) switch
        {
            (not null, not null) => $"{rule.Detail} · {resetDisplay}",
            (not null, null) => rule.Detail,
            (null, not null) => resetDisplay,
            _ => null,
        };
        if (small != null)
        {
            // 重置临近提醒：窗口大于 24 小时（7 天/30 天类）且重置时间已进入 24 小时内 → 黄色，
            // 提醒用户窗口快重置、剩余额度尽快用。5 小时等短窗口恒 <24h，不参与以免长期黄色。
            // 重置临近分级预警：短窗口（≤24h，如 5 小时）剩 1 小时黄 / 30 分钟橙红；
            // 长窗口（7 天/30 天）剩 24 小时黄 / 2 小时橙红。窗口未知按长窗口规则。
            int resetUrgency = 0; // 0 无 / 1 黄（Near）/ 2 橙红（Ahead）
            if (rule.ResetAt is { } ra && ra > DateTime.Now.AddHours(-6))
            {
                double remainMin = (ra - DateTime.Now).TotalMinutes;
                var windowHours = PaceBaseline.WindowHours(rule.Label);
                bool shortWindow = windowHours is <= 24;
                if (shortWindow)
                    resetUrgency = remainMin <= 30 ? 2 : remainMin <= 60 ? 1 : 0;
                else
                    resetUrgency = remainMin <= 120 ? 2 : remainMin <= 24 * 60 ? 1 : 0;
            }
            panel.Children.Add(new TextBlock
            {
                Text = small,
                Foreground = new SolidColorBrush(resetUrgency switch
                {
                    2 => theme.Ahead,
                    1 => theme.Near,
                    _ => (Color)ColorConverter.ConvertFromString("#8A8A95"),
                }),
                FontSize = 10.5,
                Margin = new Thickness(0, 3, 0, 0),
            });
        }
        return panel;
    }
}
