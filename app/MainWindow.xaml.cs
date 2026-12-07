using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace AIQuotaMonitor;

/// <summary>
/// 主窗口（桌面小部件）：无边框半透明圆角，可拖动、置顶可开关，
/// 定时顺序刷新各服务配额，托盘常驻。
/// </summary>
public partial class MainWindow : Window
{
    private readonly bool _testMode;
    private AppConfig _config;
    private ScrapeEngine? _engine;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Dictionary<ServiceConfig, ServiceScrapeResult> _results = new();
    private readonly Dictionary<ServiceConfig, DateTime> _nextDue = new();
    /// <summary>每个服务最后一次成功抓取结果（key = 服务稳定 id），刷新失败时的回退数据源。</summary>
    private readonly Dictionary<string, ServiceScrapeResult> _lastGood = new();
    /// <summary>已打开的历史窗口（key = 服务稳定 id），重开时聚焦而非重复打开。</summary>
    private readonly Dictionary<string, HistoryWindow> _historyWindows = new();
    private readonly Dictionary<string, CreditHistoryWindow> _creditHistoryWindows = new();
    private ServiceConfig? _refreshingService;
    private bool _refreshingAll;
    private DispatcherTimer? _timer;
    private DispatcherTimer? _uiTimer;
    private WinForms.NotifyIcon? _tray;
    private WinForms.ToolStripMenuItem? _trayRefreshItem;
    private WinForms.ToolStripMenuItem? _trayPauseItem;
    private WinForms.ToolStripMenuItem? _trayTopmostItem;
    private WinForms.ToolStripMenuItem? _trayLanguageItem;
    private WinForms.ToolStripMenuItem? _trayLangAutoItem;
    private WinForms.ToolStripMenuItem? _trayLangZhItem;
    private WinForms.ToolStripMenuItem? _trayLangEnItem;
    private WinForms.ToolStripMenuItem? _traySettingsItem;
    private WinForms.ToolStripMenuItem? _trayToggleItem;
    private WinForms.ToolStripMenuItem? _trayExitItem;
    private bool _exiting;

    public MainWindow(AppConfig config, bool testMode = false)
    {
        _config = config;
        _testMode = testMode;
        InitializeComponent();
        Backdrop.Apply(this, Backdrop.Kind.Acrylic, hideBorder: true);
        // 标题右侧灰字版本号（AssemblyVersion 三段，不带构建哈希后缀）
        var ver = typeof(MainWindow).Assembly.GetName().Version;
        VersionText.Text = ver is null ? "" : $"v{ver.Major}.{ver.Minor}.{ver.Build}";
        I18n.Changed += OnI18nChanged;
        // 按住 Ctrl 时卡片服务名变链接样式（Ctrl+点击打开官方用量页面）
        PreviewKeyDown += (s, e) => UpdateCtrlHint();
        PreviewKeyUp += (s, e) => UpdateCtrlHint();
        ApplyTexts();
        UpdateLanguageChecks();

        if (!testMode)
        {
            // 保存的位置可能因拔显示器/换分辨率落到所有屏幕外——夹回工作区，找不到则居中
            if (!double.IsNaN(config.WindowLeft) && !double.IsNaN(config.WindowTop) &&
                TryClampToScreen(config.WindowLeft, config.WindowTop, out double cx, out double cy))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = cx;
                Top = cy;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            InitTray();
            Loaded += MainWindow_Loaded;
            SeedLastGood();
        }
        ApplyConfig();
    }

    private ScrapeEngine Engine => _engine ??= new ScrapeEngine();

    /// <summary>测试模式：直接注入配置与抓取结果快照。</summary>
    public void LoadSnapshot(AppConfig config, Dictionary<ServiceConfig, ServiceScrapeResult> results)
    {
        _config = config;
        _results.Clear();
        foreach (var kv in results) _results[kv.Key] = kv.Value;
        ApplyConfig();
    }

    private void ApplyConfig()
    {
        Topmost = _config.Topmost;
        ShowInTaskbar = _config.ShowInTaskbar; // 构造期（首次 Show 前）与设置保存后都会走到这里
        Root.Background = new SolidColorBrush(Ui.ParseAcrylicTint(_config.BackgroundColor));
        Root.Opacity = _config.Opacity;
        ApplyScale();
        MenuTopmost.IsChecked = _config.Topmost;
        if (_trayTopmostItem != null) _trayTopmostItem.Checked = _config.Topmost;
        UpdatePinVisuals();
        MenuLayout.Header = _config.IsHorizontal ? I18n.T("layout_to_vertical") : I18n.T("layout_to_horizontal");
        CardsPanel.Orientation = _config.IsHorizontal ? Orientation.Horizontal : Orientation.Vertical;
        RebuildCards();
        RestartTimer();
    }

    /// <summary>界面缩放：LayoutTransform 整体缩放（含文字），窗口随内容自适应大小。</summary>
    private void ApplyScale()
    {
        double s = _config.UiScale;
        Root.LayoutTransform = Math.Abs(s - 1.0) < 0.001
            ? Transform.Identity
            : new ScaleTransform(s, s);
        ZoomResetButton.Content = $"{s:P0}";
    }

    private void Root_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        double step = e.Delta > 0 ? 0.05 : -0.05;
        double s = Math.Clamp(Math.Round((_config.UiScale + step) * 20) / 20, 0.6, 2.0);
        if (Math.Abs(s - _config.UiScale) < 0.001) return;
        _config.UiScale = s;
        ConfigStore.Save(_config);
        ApplyScale();
    }

    private void ZoomReset_Click(object sender, RoutedEventArgs e)
    {
        _config.UiScale = 1.0;
        ConfigStore.Save(_config);
        ApplyScale();
    }

    private void RebuildCards()
    {
        CardsPanel.Children.Clear();
        var services = _config.Services.Where(s => s.Enabled).ToList();
        if (services.Count == 0)
        {
            var openSettings = new Button
            {
                Content = I18n.T("settings"),
                Style = (Style)FindResource("AccentButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0),
            };
            openSettings.Click += (s, e) => OpenSettings();
            CardsPanel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = Ui.Brush("#0DFFFFFF"),
                BorderBrush = Ui.Brush("#14FFFFFF"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 12, 14, 12),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = I18n.T("no_services_hint"),
                            Foreground = Ui.Brush("#9A9AA5"),
                            FontSize = 12,
                            TextWrapping = TextWrapping.Wrap,
                        },
                        openSettings,
                    },
                },
            });
            return;
        }
        foreach (var svc in services)
        {
            var card = new ServiceCard { Tag = svc };
            card.RequestLogin += OnRequestLogin;
            card.RequestViewPage += OnRequestViewPage;
            card.RequestRefresh += OnRequestRefresh;
            card.RequestPauseToggle += OnCardPauseToggle;
            card.AltDragStarted += OnAltDragStarted;
            card.SetPaused(svc.Paused);
            card.SetBusy(_refreshingService != null);
            card.Margin = _config.IsHorizontal ? new Thickness(0, 0, 10, 0) : new Thickness(0, 0, 0, 10);
            if (_config.IsHorizontal) card.Width = 240;
            else card.MinWidth = 250;
            if (_results.TryGetValue(svc, out var res)) card.Bind(res, _config);
            else card.BindLoading(svc);
            CardsPanel.Children.Add(card);
        }
    }

    // ---------- 刷新 ----------

    private void RestartTimer()
    {
        if (!_testMode)
        {
            _timer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _timer.Tick -= Timer_Tick;
            _timer.Tick += Timer_Tick;
            _timer.Start();
            _uiTimer ??= new DispatcherTimer();
            _uiTimer.Tick -= UiTimer_Tick;
            _uiTimer.Tick += UiTimer_Tick;
        }
        UpdateClock();
        _uiTimer?.Start();
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (_uiTimer != null)
            _uiTimer.Interval = TimeSpan.FromMilliseconds(60_000 - now.Second * 1_000 - now.Millisecond);
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        UpdateClock();
        // 每分钟从缓存重绘基准线与倒计时，不触发网页抓取。
        foreach (var child in CardsPanel.Children)
        {
            if (child is ServiceCard card && card.Tag is ServiceConfig svc &&
                _results.TryGetValue(svc, out var res))
            {
                card.Bind(res, _config);
            }
        }
    }

    /// <summary>按住/松开 Ctrl 时切换卡片服务名的链接样式。</summary>
    private void UpdateCtrlHint()
    {
        bool ctrl = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0;
        foreach (var child in CardsPanel.Children)
            if (child is ServiceCard card) card.SetCtrlHint(ctrl);
    }

    // ---------- 卡片拖拽排序（虚影悬浮窗 + 本体殿后 + 迟滞提交） ----------

    private ServiceCard? _dragCard;
    private GhostWindow? _ghost;
    private System.Windows.Point _grabOffset;
    private double? _lastCommitCur;

    /// <summary>Alt+拖拽开始：本体留槽位变暗，生成位图虚影悬浮窗跟随鼠标。</summary>
    private void OnAltDragStarted(ServiceCard card, System.Windows.Point grabOffset)
    {
        _dragCard = card;
        _grabOffset = grabOffset;
        _lastCommitCur = null;
        card.SetDragDim(true);

        var bmp = new RenderTargetBitmap(
            (int)Math.Ceiling(card.ActualWidth), (int)Math.Ceiling(card.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bmp.Render(card);
        bmp.Freeze();
        _ghost = new GhostWindow(bmp, grabOffset.X, grabOffset.Y);
        UpdateGhostPosition();
        _ghost.Show();

        CaptureMouse(); // 主窗口捕获鼠标：虚影拖出窗口范围也能持续跟踪
        MouseMove += Drag_MouseMove;
        MouseLeftButtonUp += Drag_MouseUp;
    }

    /// <summary>虚影位置 = 面板原点的屏幕坐标 + 光标在面板内的位置（含 DPI 换算）。</summary>
    private void UpdateGhostPosition()
    {
        if (_ghost == null) return;
        var p = Mouse.GetPosition(CardsPanel);
        var origin = CardsPanel.PointToScreen(new System.Windows.Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(this);
        _ghost.MoveTo(new System.Windows.Point(
            origin.X / dpi.DpiScaleX + p.X,
            origin.Y / dpi.DpiScaleY + p.Y));
    }

    private void Drag_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCard == null) return;
        UpdateGhostPosition();

        // 虚影中心越过某卡片中点 → 提交换位（本体槽位变化，其他卡片动画让位）。
        // 迟滞带：距上次提交点不足 24 DIP 不再换位，防止动画期间边界振荡（抖动根源）
        var p = e.GetPosition(CardsPanel);
        var cards = CardsPanel.Children.OfType<ServiceCard>().ToList();
        bool horiz = _config.IsHorizontal;
        double cur = horiz ? p.X : p.Y;
        int index = cards.Count;
        for (int i = 0; i < cards.Count; i++)
        {
            var pos = cards[i].TranslatePoint(new System.Windows.Point(0, 0), CardsPanel);
            double mid = horiz ? pos.X + cards[i].ActualWidth / 2 : pos.Y + cards[i].ActualHeight / 2;
            if (cur < mid) { index = i; break; }
        }
        int current = cards.IndexOf(_dragCard);
        int target = index > current ? index - 1 : index;
        if (target == current) return;
        if (_lastCommitCur is double last && Math.Abs(cur - last) < 24) return;
        _lastCommitCur = cur;
        ReorderWithAnimation(_dragCard, target);
    }

    /// <summary>FLIP：记录旧布局位置 → 就地重排 → 其他卡片从旧位置缓出动画滑到新位置。</summary>
    private void ReorderWithAnimation(ServiceCard card, int newIndex)
    {
        var oldPos = new Dictionary<ServiceCard, System.Windows.Point>();
        foreach (var c in CardsPanel.Children.OfType<ServiceCard>())
            if (c != card) oldPos[c] = c.TranslatePoint(new System.Windows.Point(0, 0), CardsPanel);

        CardsPanel.Children.Remove(card);
        CardsPanel.Children.Insert(newIndex, card);
        CardsPanel.UpdateLayout();

        foreach (var kv in oldPos)
        {
            var newPos = kv.Key.TranslatePoint(new System.Windows.Point(0, 0), CardsPanel);
            double dx = kv.Value.X - newPos.X, dy = kv.Value.Y - newPos.Y;
            if (dx == 0 && dy == 0) continue;
            if (kv.Key.RenderTransform is not TranslateTransform tt)
            {
                tt = new TranslateTransform();
                kv.Key.RenderTransform = tt;
            }
            tt.X = dx;
            tt.Y = dy;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            tt.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
        }
    }

    /// <summary>松手：关闭虚影、本体恢复，按面板顺序写回配置。</summary>
    private void Drag_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragCard == null) return;
        var card = _dragCard;
        ReleaseMouseCapture();
        MouseMove -= Drag_MouseMove;
        MouseLeftButtonUp -= Drag_MouseUp;
        _ghost?.Close();
        _ghost = null;
        card.SetDragDim(false);
        _dragCard = null;

        // 启用服务按面板新顺序重排，禁用服务保持原有相对位置
        var enabledOrder = CardsPanel.Children.OfType<ServiceCard>()
            .Select(c => (ServiceConfig)c.Tag).ToList();
        var queue = new Queue<ServiceConfig>(enabledOrder);
        var reordered = _config.Services.Select(s => s.Enabled ? queue.Dequeue() : s).ToList();
        _config.Services = reordered;
        ConfigStore.Save(_config);
    }

    private async void Timer_Tick(object? sender, EventArgs e) => await RefreshAsync();

    private Task RefreshAllAsync() => RefreshAsync(all: true);

    /// <summary>指定服务和全体刷新等待刷新锁，并跳过到期时间检查。定时刷新只处理到期服务。</summary>
    private async Task RefreshAsync(ServiceConfig? target = null, bool all = false)
    {
        if (_testMode || _exiting) return;
        bool manual = all || target != null;
        try
        {
            if (manual)
                await _refreshLock.WaitAsync(_shutdownCts.Token);
            else if (!await _refreshLock.WaitAsync(0, _shutdownCts.Token))
                return;
        }
        catch (OperationCanceledException) when (_exiting)
        {
            return;
        }
        try
        {
            if (_exiting || _config.ScrapingPaused) return;
            ServiceConfig[] services = target == null ? _config.Services.ToArray() : [target];
            foreach (var requested in services)
            {
                if (_config.ScrapingPaused) return;
                if (GetCurrentService(requested) is not { Enabled: true, Paused: false } svc) continue;
                if (!manual && _nextDue.TryGetValue(svc, out var due) && DateTime.Now < due) continue;
                SetBusy(svc, all);
                _results.TryGetValue(svc, out var prev);
                // 订阅信息变化慢：没有独立订阅页时在用量页顺带扫（每次都取）；
                // 需跳转订阅页时按 6 小时缓存，避免每次刷新多一次导航
                bool fetchSub = string.IsNullOrWhiteSpace(ScrapeEngine.GetSubscriptionUrl(svc))
                    || prev?.Subscription == null
                    || prev.SubscriptionFetchedAt < DateTimeOffset.Now.AddHours(-6);
                ServiceScrapeResult res;
                try
                {
                    var engine = Engine;
                    res = await ScrapeRecovery.RunAsync(svc,
                        ct => engine.ScrapeAsync(svc, fetchSub,
                            timeoutSeconds: _config.ScrapeTimeoutSeconds, ct),
                        ScrapeRecovery.OverallTimeout(_config.ScrapeTimeoutSeconds, svc.ExtraWaitSeconds),
                        ResetEngine, _shutdownCts.Token);
                }
                catch (OperationCanceledException) when (_exiting)
                {
                    return;
                }
                catch (Exception ex)
                {
                    res = new ServiceScrapeResult
                    {
                        Service = svc,
                        Status = ScrapeStatus.Error,
                        ErrorMessage = ex.Message,
                    };
                }
                if (_exiting) return;
                if (!_config.Services.Contains(svc))
                {
                    // 保存设置会替换实例。只有服务配置未变，才将进行中的结果交给新实例。
                    var current = GetCurrentService(svc);
                    if (current == null || ConfigStore.Fingerprint(current) != ConfigStore.Fingerprint(svc)) continue;
                    svc = current;
                    res.Service = current;
                }
                if (!fetchSub && prev?.Subscription != null)
                {
                    res.Subscription = prev.Subscription;
                    res.SubscriptionFetchedAt = prev.SubscriptionFetchedAt;
                }
                MergeCredits(prev, res);
                if (res.Status == ScrapeStatus.Ok && svc.Id != null)
                {
                    _lastGood[svc.Id] = res;
                    LastGoodStore.Save(BuildLastGoodSnapshot());
                    RecordHistory(svc, res);
                    _results[svc] = res;
                }
                else if (res.Status == ScrapeStatus.Error && svc.Id != null && _lastGood.TryGetValue(svc.Id, out var good))
                {
                    // 刷新失败回退到最后一次成功数据 + 卡片显示警告（优于整张卡片变红字错误）
                    _results[svc] = ComposeStale(good, res, fromDisk: false);
                }
                else
                {
                    _results[svc] = res;
                }
                _nextDue[svc] = DateTime.Now.AddMinutes(Math.Max(1, svc.RefreshIntervalMinutes ?? _config.RefreshIntervalMinutes));
                NotifyIfLoginNeeded(svc, prev, res);
                NotifyQuotaThreshold(svc, prev, res);
                UpdateCard(svc, res);
            }
        }
        finally
        {
            try { SetBusy(null); }
            finally { _refreshLock.Release(); }
        }
    }

    private ServiceConfig? GetCurrentService(ServiceConfig service)
    {
        if (_config.Services.Contains(service)) return service;
        return service.Id == null ? null : _config.Services.FirstOrDefault(s => s.Id == service.Id);
    }

    private void ResetEngine()
    {
        var previous = _engine;
        _engine = null;
        previous?.Dispose();
    }

    private void SetBusy(ServiceConfig? service, bool all = false)
    {
        _refreshingService = service;
        _refreshingAll = all;
        UpdateButtonStates();
        foreach (var child in CardsPanel.Children)
            if (child is ServiceCard c) c.SetBusy(service != null);
    }

    /// <summary>显示全体刷新、当前服务或全局暂停，并同步刷新按钮状态。</summary>
    private void UpdateButtonStates()
    {
        RefreshButton.IsEnabled = _refreshingService == null && !_config.ScrapingPaused;
        if (_config.ScrapingPaused)
        {
            BusyText.Text = I18n.T("scraping_paused_hint");
            BusyText.Visibility = Visibility.Visible;
        }
        else if (_refreshingService is { } service)
        {
            BusyText.Text = _refreshingAll ? I18n.T("refreshing_all") : I18n.T("refreshing_service", service.Name);
            BusyText.Visibility = Visibility.Visible;
        }
        else
        {
            BusyText.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>全局暂停/继续切换：持久化，恢复时立即全量刷新。</summary>
    private void ToggleGlobalPause()
    {
        _config.ScrapingPaused = !_config.ScrapingPaused;
        ConfigStore.Save(_config);
        UpdatePauseVisuals();
        UpdateButtonStates();
        if (!_config.ScrapingPaused) _ = RefreshAllAsync();
    }

    /// <summary>暂停按钮图标与菜单勾选项随状态同步。</summary>
    private void UpdatePauseVisuals()
    {
        bool paused = _config.ScrapingPaused;
        PauseButton.Content = paused ? "\uE768" : "\uE769";
        PauseButton.ToolTip = I18n.T(paused ? "resume_scraping" : "pause_scraping");
        MenuPause.IsChecked = paused;
        if (_trayPauseItem != null) _trayPauseItem.Checked = paused;
    }

    private void PauseButton_Click(object sender, RoutedEventArgs e) => ToggleGlobalPause();

    private void MenuPause_Click(object sender, RoutedEventArgs e) => ToggleGlobalPause();

    /// <summary>卡片级暂停切换：持久化，恢复时立即刷新该服务。</summary>
    private void OnCardPauseToggle(ServiceConfig svc)
    {
        svc.Paused = !svc.Paused;
        ConfigStore.Save(_config);
        foreach (var child in CardsPanel.Children)
            if (child is ServiceCard card && ReferenceEquals(card.Tag, svc))
                card.SetPaused(svc.Paused);
        if (!svc.Paused) _ = RefreshAsync(svc);
    }

    internal static void MergeCredits(ServiceScrapeResult? previous, ServiceScrapeResult current)
    {
        if (current.Credits == null) current.Credits = previous?.Credits;
    }

    /// <summary>合成可显示的「陈旧数据」结果：行用上次成功数据（Status=Ok 使卡片正常渲染行），
    /// 附带陈旧标记由卡片渲染警告行；Time 保留数据的原时间，与警告行一致。</summary>
    private static ServiceScrapeResult ComposeStale(ServiceScrapeResult good, ServiceScrapeResult? failed, bool fromDisk) => new()
    {
        Service = good.Service,
        Status = ScrapeStatus.Ok,
        Rules = good.Rules,
        Subscription = good.Subscription,
        SubscriptionFetchedAt = good.SubscriptionFetchedAt,
        BonusResets = good.BonusResets,
        Credits = good.Credits,
        SuggestLogin = failed?.SuggestLogin ?? false,
        StaleError = failed?.ErrorMessage,
        StaleFromDisk = fromDisk,
        Time = good.Time,
    };

    /// <summary>启动时从 lastgood.json 恢复上次成功结果：卡片立即显示上次会话数据（标陈旧），首次成功刷新后替换。</summary>
    private void SeedLastGood()
    {
        foreach (var kv in LastGoodStore.Load())
        {
            var svc = _config.Services.FirstOrDefault(s => s.Id == kv.Key);
            if (svc == null || kv.Value.Status != ScrapeStatus.Ok || kv.Value.Rules.Count == 0) continue;
            kv.Value.Service = svc; // 恢复的结果不含 Service 实例，重新挂到当前配置的活实例
            _lastGood[kv.Key] = kv.Value;
            _results[svc] = ComposeStale(kv.Value, failed: null, fromDisk: true);
        }
    }

    /// <summary>lastgood 快照：只保留当前配置仍存在的服务（顺带清理已删除服务的条目）。</summary>
    private Dictionary<string, ServiceScrapeResult> BuildLastGoodSnapshot()
    {
        var snap = new Dictionary<string, ServiceScrapeResult>();
        foreach (var s in _config.Services)
            if (s.Id != null && _lastGood.TryGetValue(s.Id, out var r)) snap[s.Id] = r;
        return snap;
    }

    /// <summary>成功抓取后保存配额百分比样本与 Codex Credit 流水；完整分页快照用于修复旧重复记录。</summary>
    private void RecordHistory(ServiceConfig svc, ServiceScrapeResult res)
    {
        if (!_config.RecordHistory || svc.Id == null) return;
        var samples = new List<HistorySample>();
        foreach (var r in res.Rules)
        {
            if (r.Error != null || r.Percent == null) continue;
            samples.Add(new HistorySample
            {
                T = res.Time,
                Svc = svc.Id,
                Rule = r.Label,
                // 结果模型无 id：按标签回查配置规则取稳定 id（标签此刻仍一致）
                RuleId = svc.Rules.FirstOrDefault(rr => rr.Label == r.Label)?.Id,
                Pct = r.Percent.Value,
                Detail = r.Detail,
                ResetAt = r.ResetAt,
            });
        }
        HistoryStore.Append(samples);
        if (res.Credits is { HistoryComplete: true } complete)
            CreditHistoryStore.Replace(svc.Id, complete.History);
        else if (res.Credits?.History.Count > 0)
            CreditHistoryStore.Merge(svc.Id, res.Credits.History);
    }

    /// <summary>服务从正常变为「需要登录」时弹托盘气泡提醒（如阿里云会话级票据失效）。</summary>
    private void NotifyIfLoginNeeded(ServiceConfig svc, ServiceScrapeResult? prev, ServiceScrapeResult res)
    {
        static bool NeedsLogin(ServiceScrapeResult r) =>
            r.Status == ScrapeStatus.NeedLogin || (r.Status == ScrapeStatus.Error && r.SuggestLogin)
            || (r.StaleError != null && r.SuggestLogin); // 陈旧视图+建议登录期间不重复弹气泡
        if (!NeedsLogin(res) || (prev != null && NeedsLogin(prev)) || _tray == null) return;
        try
        {
            _tray.ShowBalloonTip(6000, I18n.T("app_title"),
                I18n.T("login_expired_balloon", svc.Name),
                WinForms.ToolTipIcon.Warning);
        }
        catch { /* 气泡失败不影响主流程 */ }
    }

    private void UpdateCard(ServiceConfig svc, ServiceScrapeResult res)
    {
        foreach (var child in CardsPanel.Children)
        {
            if (child is ServiceCard card && ReferenceEquals(card.Tag, svc))
            {
                card.Bind(res, _config);
                break;
            }
        }
    }

    // ---------- 登录 ----------

    private void OnRequestRefresh(ServiceConfig svc) => _ = RefreshAsync(svc);

    private void OnRequestLogin(ServiceConfig svc) => OpenServiceWindow(svc, viewOnly: false);

    private void OnRequestViewPage(ServiceConfig svc) => OpenServiceWindow(svc, viewOnly: true);

    /// <summary>点击配额行打开用量历史窗口；同服务窗口已开则聚焦并切到对应规则。</summary>
    private void OnRequestHistory(ServiceConfig svc, string ruleLabel)
    {
        if (_testMode || svc.Id == null) return;
        if (_historyWindows.TryGetValue(svc.Id, out var open))
        {
            open.FocusRule(ruleLabel);
            open.Activate();
            return;
        }
        var win = new HistoryWindow(svc, ruleLabel, _config) { Owner = this };
        _historyWindows[svc.Id] = win;
        win.Closed += (s, e) => _historyWindows.Remove(svc.Id);
        win.Show();
    }

    private void OnRequestCreditHistory(ServiceConfig svc)
    {
        if (_testMode || svc.Id == null) return;
        if (_creditHistoryWindows.TryGetValue(svc.Id, out var open))
        {
            open.Activate();
        }
        else
        {
            var win = new CreditHistoryWindow(svc, _config) { Owner = this };
            _creditHistoryWindows[svc.Id] = win;
            win.Closed += (s, e) => _creditHistoryWindows.Remove(svc.Id);
            win.Show();
        }
        _ = RefreshAsync(svc);
    }

    /// <summary>打开内置浏览器窗口（登录或仅查看页面）；关闭后立即重新抓取该服务。
    /// 开启「独立会话」的服务使用自己的浏览器 profile，登录态互不影响。</summary>
    private async void OpenServiceWindow(ServiceConfig svc, bool viewOnly)
    {
        try
        {
            var env = await Engine.GetEnvironmentForAsync(svc);
            if (_exiting) return;
            var login = new LoginWindow(env, svc.Url, svc.Name, viewOnly) { Owner = this };
            login.Closed += async (s, e) =>
            {
                if (_exiting) return;
                try
                {
                    // 登录页关闭时先落盘；即使随后因官网改版导致抓取失败，登录态也不会随进程退出丢失。
                    var saved = await Engine.SaveSessionAsync();
                    if (!saved.Success && !_exiting)
                    {
                        System.Windows.MessageBox.Show(this,
                            I18n.T("cookie_save_failed", saved.ErrorCode ?? "Unknown"), "AIQuotaMonitor",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    if (_exiting) return;
                    await RefreshAsync(svc);
                }
                catch (OperationCanceledException) when (_exiting) { }
                catch (Exception ex)
                {
                    if (!_exiting)
                    {
                        System.Windows.MessageBox.Show(this, I18n.T("cookie_save_failed", ex.GetType().Name),
                            "AIQuotaMonitor", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
            };
            login.Show();
        }
        catch (Exception ex)
        {
            if (!_exiting)
            {
                System.Windows.MessageBox.Show(this, I18n.T("open_login_failed") + ex.Message, "AIQuotaMonitor",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    // ---------- 窗口行为 ----------

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 按住 Alt 时是卡片拖拽排序，窗口拖动让路（否则 DragMove 会吃掉事件，卡片永远拖不动）
        if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Alt) != 0) return;
        // 按住任意空白处拖动（按钮除外），拖动结束自动保存位置
        if (e.LeftButton == MouseButtonState.Pressed && !Ui.IsOnButton(e.OriginalSource as DependencyObject))
        {
            // DragMove 的 modal loop 会吞掉 MouseUp，点击判定放这里：松手后无位移 = 点击，
            // 落在配额行上则打开历史窗口（按住拖动仍照常拖窗口）
            var down = Mouse.GetPosition(this);
            var source = e.OriginalSource as DependencyObject;
            DragMove();
            SavePosition();
            var up = Mouse.GetPosition(this);
            if (Math.Abs(up.X - down.X) < 5 && Math.Abs(up.Y - down.Y) < 5)
                TryOpenHistoryFromClick(source);
        }
    }

    /// <summary>点击起点向上命中：先碰到带规则标签 Tag 的配额行则打开历史；先到卡片边界则普通点击。</summary>
    private void TryOpenHistoryFromClick(DependencyObject? source)
    {
        string? rule = null;
        for (var d = source; d != null; d = VisualTreeHelper.GetParent(d) ?? (d as FrameworkElement)?.Parent)
        {
            if (rule == null && d is FrameworkElement fe && fe.Tag is string label)
            {
                rule = label;
                continue;
            }
            if (d is ServiceCard card && card.Tag is ServiceConfig svc)
            {
                if (rule == ServiceCard.CreditHistoryMarker) OnRequestCreditHistory(svc);
                else if (rule != null) OnRequestHistory(svc, rule);
                return;
            }
        }
    }

    /// <summary>把保存的窗口位置夹回任一屏幕工作区；完全找不到可见屏幕返回 false（调用方居中）。</summary>
    private static bool TryClampToScreen(double x, double y, out double cx, out double cy)
    {
        cx = x;
        cy = y;
        var probe = new System.Drawing.Rectangle((int)x, (int)y, 200, 200);
        var screens = WinForms.Screen.AllScreens;
        if (!screens.Any(s => s.WorkingArea.IntersectsWith(probe))) return false;
        var area = screens
            .OrderByDescending(s => System.Drawing.Rectangle.Intersect(s.WorkingArea, probe).Width
                * System.Drawing.Rectangle.Intersect(s.WorkingArea, probe).Height)
            .First().WorkingArea;
        cx = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - 200));
        cy = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - 200));
        return true;
    }

    /// <summary>任一配额向上跨过阈值时弹一次托盘气泡（小部件常被隐藏，90% 这类状态需要主动提醒）。</summary>
    private void NotifyQuotaThreshold(ServiceConfig svc, ServiceScrapeResult? prev, ServiceScrapeResult res)
    {
        if (!_config.NotifyQuotaEnabled || _tray == null || res.Status != ScrapeStatus.Ok) return;
        double th = _config.NotifyQuotaPercent;
        foreach (var r in res.Rules)
        {
            if (r.Percent == null || r.Percent < th) continue;
            double? before = prev?.Rules.FirstOrDefault(p => p.Label == r.Label)?.Percent;
            if (before == null || before >= th) continue;
            _tray.ShowBalloonTip(6000, I18n.T("app_title"),
                I18n.T("quota_threshold_balloon", svc.Name, r.Label, r.Percent.Value.ToString("0.#")),
                WinForms.ToolTipIcon.Warning);
        }
    }

    private void SavePosition()
    {
        if (_testMode || !IsLoaded || double.IsNaN(Left) || double.IsNaN(Top)) return;
        _config.WindowLeft = Left;
        _config.WindowTop = Top;
        ConfigStore.Save(_config);
    }

    /// <summary>唤起（托盘单击）：已隐藏则先显示，然后无条件置前；永不隐藏。
    /// 不用 IsActive 判断「在最前就隐藏」——托盘弹层/新任务栏点击会抢焦点，该信号不可靠。</summary>
    private void SummonWindow()
    {
        UpdateClock();
        if (!IsVisible) Show();
        // 置前：Topmost 先置真再回配置值——非置顶窗口也能越过当前前台窗口（仅 Activate 不保证）
        Activate();
        Topmost = true;
        Topmost = _config.Topmost;
    }

    /// <summary>字面切换（托盘菜单「显示 / 隐藏窗口」，用户点了明确标签，不依赖焦点状态）：可见→隐藏；隐藏→显示并置前。</summary>
    private void ToggleVisibility()
    {
        if (IsVisible)
        {
            SavePosition();
            Hide();
        }
        else
        {
            SummonWindow();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_testMode && !_exiting)
        {
            // 关闭即隐藏，程序留在托盘
            e.Cancel = true;
            SavePosition();
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    private async void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _timer?.Stop();
        _uiTimer?.Stop();
        _shutdownCts.Cancel();
        SavePosition();
        if (_tray != null) _tray.Visible = false;
        try
        {
            // WebView2 个别 API 不接受 CancellationToken；排空/保存各设上限，确保 finally 必达。
            bool refreshDrained;
            using (var drainCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                try
                {
                    await _refreshLock.WaitAsync(drainCts.Token);
                    _refreshLock.Release();
                    refreshDrained = true;
                }
                catch (OperationCanceledException)
                {
                    refreshDrained = false;
                    System.Diagnostics.Trace.TraceWarning("[MainWindow] Refresh drain timed out on exit.");
                }
            }

            if (refreshDrained && _engine != null)
            {
                var saveTask = _engine.SaveSessionAsync();
                if (await CompletesWithinAsync(saveTask, TimeSpan.FromSeconds(5)))
                {
                    var saved = await saveTask;
                    if (!saved.Success)
                        System.Diagnostics.Trace.TraceWarning("[MainWindow] Final session save failed: {0}", saved.ErrorCode);
                }
                else
                {
                    ObserveLateFailure(saveTask);
                    System.Diagnostics.Trace.TraceWarning("[MainWindow] Final session save timed out on exit.");
                }
            }
        }
        catch (Exception ex)
        {
            // 退出必须继续；只记录异常类型，绝不记录认证资料。
            System.Diagnostics.Trace.TraceError("[MainWindow] Session save on exit failed: {0}", ex.GetType().Name);
        }
        finally
        {
            _tray?.Dispose();
            _engine?.Dispose();
            _shutdownCts.Dispose();
            System.Windows.Application.Current.Shutdown();
        }
    }

    internal static async Task<bool> CompletesWithinAsync(Task task, TimeSpan timeout) =>
        await Task.WhenAny(task, Task.Delay(timeout)) == task;

    private static void ObserveLateFailure(Task task) =>
        _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    // ---------- 启动 ----------

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            ScrapeEngine.CheckRuntime();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, I18n.T("missing_runtime_title"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        await RefreshAllAsync();
        if (!_exiting && Engine.SessionRestoreErrorCode is { } restoreError)
        {
            System.Windows.MessageBox.Show(this, I18n.T("cookie_restore_failed", restoreError),
                "AIQuotaMonitor", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------- 菜单与标题按钮 ----------

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => _ = RefreshAllAsync();

    private void HideButton_Click(object sender, RoutedEventArgs e)
    {
        SavePosition();
        Hide();
    }

    private void MenuRefresh_Click(object sender, RoutedEventArgs e) => _ = RefreshAllAsync();

    private void MenuTopmost_Click(object sender, RoutedEventArgs e) => SetTopmost(MenuTopmost.IsChecked);

    private void PinButton_Click(object sender, RoutedEventArgs e) => SetTopmost(!_config.Topmost);

    /// <summary>置顶状态统一入口：配置、窗口、右键菜单、托盘菜单、标题栏钉按钮全部同步并持久化。</summary>
    private void SetTopmost(bool on)
    {
        _config.Topmost = on;
        Topmost = on;
        MenuTopmost.IsChecked = on;
        if (_trayTopmostItem != null) _trayTopmostItem.Checked = on;
        UpdatePinVisuals();
        ConfigStore.Save(_config);
    }

    /// <summary>钉按钮外观随置顶状态同步：置顶时实心图钉 + 主题强调色，否则空心图钉。</summary>
    private void UpdatePinVisuals()
    {
        bool pinned = _config.Topmost;
        PinButton.Content = pinned ? "\uE842" : "\uE718"; // PinnedFill / Pin
        PinButton.Foreground = pinned
            ? new SolidColorBrush(ColorTheme.Resolve(_config).Accent)
            : Ui.Brush("#B9B9C4"); // 与 IconButtonStyle 默认前景一致
        PinButton.ToolTip = I18n.T(pinned ? "unpin_top" : "pin_top");
    }

    private void MenuLayout_Click(object sender, RoutedEventArgs e)
    {
        _config.Layout = _config.IsHorizontal ? "vertical" : "horizontal";
        ConfigStore.Save(_config);
        ApplyConfig();
    }

    private void MenuSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void MenuHide_Click(object sender, RoutedEventArgs e)
    {
        SavePosition();
        Hide();
    }

    private void MenuExit_Click(object sender, RoutedEventArgs e) => ExitApp();

    // ---------- 语言切换 ----------

    private void MenuLangAuto_Click(object sender, RoutedEventArgs e) => SetLanguage(I18n.LangAuto);
    private void MenuLangZh_Click(object sender, RoutedEventArgs e) => SetLanguage(I18n.LangZh);
    private void MenuLangEn_Click(object sender, RoutedEventArgs e) => SetLanguage(I18n.LangEn);

    /// <summary>切换 UI 语言：持久化到 config.json 并立即生效（无需重启）。</summary>
    public void SetLanguage(string cfgLang)
    {
        _config.Language = cfgLang;
        ConfigStore.Save(_config);
        I18n.Set(cfgLang); // 生效语言变化时触发 Changed → OnI18nChanged
        UpdateLanguageChecks();
    }

    /// <summary>I18n.Changed 处理：刷新窗口文案、重建卡片与托盘文本。</summary>
    private void OnI18nChanged()
    {
        ApplyTexts();
        RebuildCards();
    }

    /// <summary>把当前语言的所有窗口/菜单/托盘文案刷一遍（构造时与语言切换时调用）。</summary>
    private void ApplyTexts()
    {
        TitleText.Text = I18n.T("app_title");
        MenuRefresh.Header = I18n.T("refresh_now");
        MenuPause.Header = I18n.T("pause_scraping");
        MenuTopmost.Header = I18n.T("topmost");
        MenuLayout.Header = _config.IsHorizontal ? I18n.T("layout_to_vertical") : I18n.T("layout_to_horizontal");
        MenuLanguage.Header = I18n.T("language_menu");
        MenuLangAuto.Header = I18n.T("language_auto");
        MenuLangZh.Header = I18n.T("language_zh");
        MenuLangEn.Header = I18n.T("language_en");
        MenuSettings.Header = I18n.T("settings");
        MenuHide.Header = I18n.T("hide_window");
        MenuExit.Header = I18n.T("exit");
        RefreshButton.ToolTip = I18n.T("refresh_now");
        ZoomResetButton.ToolTip = I18n.T("zoom_reset_tip");
        HideButton.ToolTip = I18n.T("hide_window_tray");
        UpdatePauseVisuals();
        UpdatePinVisuals();
        UpdateButtonStates();

        if (_tray != null) _tray.Text = I18n.T("app_title");
        if (_trayRefreshItem != null) _trayRefreshItem.Text = I18n.T("refresh_now");
        if (_trayPauseItem != null) _trayPauseItem.Text = I18n.T("pause_scraping");
        if (_trayTopmostItem != null) _trayTopmostItem.Text = I18n.T("topmost");
        if (_trayLanguageItem != null) _trayLanguageItem.Text = I18n.T("language_menu");
        if (_trayLangAutoItem != null) _trayLangAutoItem.Text = I18n.T("language_auto");
        if (_trayLangZhItem != null) _trayLangZhItem.Text = I18n.T("language_zh");
        if (_trayLangEnItem != null) _trayLangEnItem.Text = I18n.T("language_en");
        if (_traySettingsItem != null) _traySettingsItem.Text = I18n.T("settings");
        if (_trayToggleItem != null) _trayToggleItem.Text = I18n.T("show_hide_window");
        if (_trayExitItem != null) _trayExitItem.Text = I18n.T("exit");
    }

    /// <summary>同步右键菜单与托盘菜单中语言单选项的勾选状态。</summary>
    private void UpdateLanguageChecks()
    {
        var lang = _config.Language;
        MenuLangAuto.IsChecked = lang == I18n.LangAuto;
        MenuLangZh.IsChecked = lang == I18n.LangZh;
        MenuLangEn.IsChecked = lang == I18n.LangEn;
        if (_trayLangAutoItem != null) _trayLangAutoItem.Checked = lang == I18n.LangAuto;
        if (_trayLangZhItem != null) _trayLangZhItem.Checked = lang == I18n.LangZh;
        if (_trayLangEnItem != null) _trayLangEnItem.Checked = lang == I18n.LangEn;
    }

    private void OpenSettings()
    {
        var win = new SettingsWindow(_config, () => Engine) { Owner = this };
        if (win.ShowDialog() == true && win.ResultConfig != null)
        {
            // 新旧服务先按稳定 id 匹配（无 id 的旧配置回退指纹）：
            // 显示数据（含陈旧合成结果）随 id carry；刷新计时仅在配置未变时 carry，编辑过的服务立即刷新
            var oldById = new Dictionary<string, ServiceConfig>();
            var oldByFingerprint = new Dictionary<string, ServiceConfig>();
            foreach (var s in _config.Services)
            {
                if (s.Id != null) oldById[s.Id] = s;
                oldByFingerprint[ConfigStore.Fingerprint(s)] = s;
            }

            var newConfig = win.ResultConfig;
            var carriedResults = new Dictionary<ServiceConfig, ServiceScrapeResult>();
            var carriedDue = new Dictionary<ServiceConfig, DateTime>();
            foreach (var s in newConfig.Services)
            {
                ServiceConfig? old = s.Id != null && oldById.TryGetValue(s.Id, out var byId) ? byId
                    : oldByFingerprint.TryGetValue(ConfigStore.Fingerprint(s), out var byFp) ? byFp
                    : null;
                if (old == null) continue;
                if (_results.TryGetValue(old, out var r)) carriedResults[s] = r;
                if (ConfigStore.Fingerprint(old) == ConfigStore.Fingerprint(s) && _nextDue.TryGetValue(old, out var d))
                    carriedDue[s] = d;
            }

            // carry 過來的結果 Service 仍指向舊配置實例：重掛到新實例，避免卡片按鈕/名稱短暫指到舊物件
            foreach (var kv in carriedResults) kv.Value.Service = kv.Key;

            _config = newConfig;
            if (!ConfigStore.Save(_config))
                System.Windows.MessageBox.Show(this, I18n.T("config_save_failed"), I18n.T("settings_box_title"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            Ui.AutoStart.Sync(_config.AutoStart);
            I18n.Set(_config.Language); // 设置面板里改了语言时立即生效
            UpdateLanguageChecks();
            _results.Clear();
            foreach (var kv in carriedResults) _results[kv.Key] = kv.Value;
            _nextDue.Clear();
            foreach (var kv in carriedDue) _nextDue[kv.Key] = kv.Value;
            ApplyConfig();
            _ = RefreshAsync(); // 无到期时间的服务（新增/变更）会立即刷新，其余跳过
        }
    }

    // ---------- 托盘 ----------

    private void InitTray()
    {
        var menu = new WinForms.ContextMenuStrip();
        _trayRefreshItem = new WinForms.ToolStripMenuItem(I18n.T("refresh_now"));
        _trayRefreshItem.Click += (s, e) => Dispatcher.Invoke(() => _ = RefreshAllAsync());
        menu.Items.Add(_trayRefreshItem);

        _trayPauseItem = new WinForms.ToolStripMenuItem(I18n.T("pause_scraping"))
        {
            CheckOnClick = true,
            Checked = _config.ScrapingPaused,
        };
        _trayPauseItem.CheckedChanged += (s, e) =>
        {
            if (_trayPauseItem.Checked != _config.ScrapingPaused)
                Dispatcher.Invoke(ToggleGlobalPause);
        };
        menu.Items.Add(_trayPauseItem);

        _trayTopmostItem = new WinForms.ToolStripMenuItem(I18n.T("topmost"))
        {
            CheckOnClick = true,
            Checked = _config.Topmost,
        };
        _trayTopmostItem.CheckedChanged += (s, e) =>
        {
            if (_trayTopmostItem.Checked != _config.Topmost)
                Dispatcher.Invoke(() => SetTopmost(_trayTopmostItem.Checked));
        };
        menu.Items.Add(_trayTopmostItem);

        // 语言子菜单：跟随系统 / 中文 / English（单选，切换立即生效并持久化）
        _trayLangAutoItem = new WinForms.ToolStripMenuItem(I18n.T("language_auto"));
        _trayLangAutoItem.Click += (s, e) => Dispatcher.Invoke(() => SetLanguage(I18n.LangAuto));
        _trayLangZhItem = new WinForms.ToolStripMenuItem(I18n.T("language_zh"));
        _trayLangZhItem.Click += (s, e) => Dispatcher.Invoke(() => SetLanguage(I18n.LangZh));
        _trayLangEnItem = new WinForms.ToolStripMenuItem(I18n.T("language_en"));
        _trayLangEnItem.Click += (s, e) => Dispatcher.Invoke(() => SetLanguage(I18n.LangEn));
        _trayLanguageItem = new WinForms.ToolStripMenuItem(I18n.T("language_menu"));
        _trayLanguageItem.DropDownItems.Add(_trayLangAutoItem);
        _trayLanguageItem.DropDownItems.Add(_trayLangZhItem);
        _trayLanguageItem.DropDownItems.Add(_trayLangEnItem);
        menu.Items.Add(_trayLanguageItem);
        UpdateLanguageChecks();

        menu.Items.Add(new WinForms.ToolStripSeparator());
        _traySettingsItem = new WinForms.ToolStripMenuItem(I18n.T("settings"));
        _traySettingsItem.Click += (s, e) => Dispatcher.Invoke(OpenSettings);
        menu.Items.Add(_traySettingsItem);
        _trayToggleItem = new WinForms.ToolStripMenuItem(I18n.T("show_hide_window"));
        _trayToggleItem.Click += (s, e) => Dispatcher.Invoke(ToggleVisibility);
        menu.Items.Add(_trayToggleItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        _trayExitItem = new WinForms.ToolStripMenuItem(I18n.T("exit"));
        _trayExitItem.Click += (s, e) => Dispatcher.Invoke(ExitApp);
        menu.Items.Add(_trayExitItem);

        _tray = new WinForms.NotifyIcon
        {
            Icon = IconHelper.CreateIcon(),
            Text = I18n.T("app_title"),
            Visible = true,
            ContextMenuStrip = menu,
        };
        // 单击唤起（只显示+置前，永不隐藏）。NotifyIcon 的 MouseEventArgs.Clicks 恒为 0
        // （源码硬编码），不能用；双击防重由 NotifyIcon 内部 _doubleClick 旗标保证：
        // 双击手势的第二击不会触发 MouseClick。
        _tray.MouseClick += (s, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                Dispatcher.Invoke(SummonWindow);
        };
    }
}
