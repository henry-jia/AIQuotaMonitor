using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AIQuotaMonitor;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

/// <summary>应用配置（持久化到 config.json，camelCase）。</summary>
public class AppConfig : ObservableObject
{
    public const byte DefaultBackgroundTintAlpha = 0x66;
    public const string DefaultBackgroundColor = "#6614141B";

    private IList<ServiceConfig> _services = new List<ServiceConfig>();
    public IList<ServiceConfig> Services { get => _services; set => Set(ref _services, value); }

    private int _refreshIntervalMinutes = 5;
    public int RefreshIntervalMinutes { get => _refreshIntervalMinutes; set => Set(ref _refreshIntervalMinutes, Math.Max(1, value)); }

    /// <summary>"vertical" 纵向罗列 / "horizontal" 横向铺开。</summary>
    private string _layout = "vertical";
    public string Layout { get => _layout; set => Set(ref _layout, value); }

    private bool _topmost = true;
    public bool Topmost { get => _topmost; set => Set(ref _topmost, value); }

    /// <summary>在任务栏显示窗口占位：被其他窗口挡住时点任务栏快速唤起（隐藏到托盘时不占位）。</summary>
    private bool _showInTaskbar = true;
    public bool ShowInTaskbar { get => _showInTaskbar; set => Set(ref _showInTaskbar, value); }

    private double _opacity = 0.92;
    public double Opacity { get => _opacity; set => Set(ref _opacity, Math.Clamp(value, 0.3, 1.0)); }

    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;

    /// <summary>统一重置时间的显示格式（DateFormat 生效）。</summary>
    private bool _unifiedDateFormat = true;
    public bool UnifiedDateFormat { get => _unifiedDateFormat; set => Set(ref _unifiedDateFormat, value); }

    /// <summary>重置时间显示格式（.NET 格式串），设置界面提供预设也允许自定义。</summary>
    private string _dateFormat = "MM-dd HH:mm";
    public string DateFormat { get => _dateFormat; set => Set(ref _dateFormat, value); }

    /// <summary>显示剩余重置时间：临近显示「N 小时/分后重置」，超过阈值（RemainingThresholdDays）直接显示具体日期。</summary>
    private bool _showRemainingTime = true;
    public bool ShowRemainingTime { get => _showRemainingTime; set => Set(ref _showRemainingTime, value); }

    /// <summary>在进度条上显示时间基准竖线（按时间均匀消耗此刻应到的位置）。</summary>
    private bool _showPaceBaseline = true;
    public bool ShowPaceBaseline { get => _showPaceBaseline; set => Set(ref _showPaceBaseline, value); }

    /// <summary>全局暂停抓取（不访问任何供应商）；界面倒计时/基准线照常每分钟更新。</summary>
    private bool _scrapingPaused;
    public bool ScrapingPaused { get => _scrapingPaused; set => Set(ref _scrapingPaused, value); }

    /// <summary>小部件背景色（hex，默认深色；Acrylic 下作为 tint，alpha 决定毛玻璃透出程度）。</summary>
    private string _backgroundColor = DefaultBackgroundColor;
    public string BackgroundColor { get => _backgroundColor; set => Set(ref _backgroundColor, value); }

    /// <summary>界面缩放倍数（滚轮调整，1.0 = 100%）。</summary>
    private double _uiScale = 1.0;
    public double UiScale { get => _uiScale; set => Set(ref _uiScale, Math.Clamp(value, 0.6, 2.0)); }

    /// <summary>剩余时间倒计时显示的阈值（天）：重置时间距今少于此值显示倒计时，否则显示具体日期。</summary>
    private int _remainingThresholdDays = 7;
    public int RemainingThresholdDays { get => _remainingThresholdDays; set => Set(ref _remainingThresholdDays, Math.Clamp(value, 1, 365)); }

    /// <summary>UI 语言："auto" 跟随系统 / "zh" 中文 / "en" English。</summary>
    private string _language = "auto";
    public string Language { get => _language; set => Set(ref _language, value); }

    /// <summary>全局颜色主题（预设 key 或自定义 hex）。缺省蔚蓝。</summary>
    private ThemeConfig _theme = new();
    public ThemeConfig Theme { get => _theme; set => Set(ref _theme, value); }

    /// <summary>记录配额百分比与 Codex Credit 流水到本机历史文件（不上传）。</summary>
    private bool _recordHistory = true;
    public bool RecordHistory { get => _recordHistory; set => Set(ref _recordHistory, value); }

    /// <summary>页面加载超时上限（秒）；渲染慢的页面可调大。失败时卡片仍回退显示上次成功数据。</summary>
    private int _scrapeTimeoutSeconds = 30;
    public int ScrapeTimeoutSeconds { get => _scrapeTimeoutSeconds; set => Set(ref _scrapeTimeoutSeconds, Math.Clamp(value, 10, 300)); }

    /// <summary>开机自启（HKCU Run 键，路径随当前 exe 自愈）。</summary>
    private bool _autoStart;
    public bool AutoStart { get => _autoStart; set => Set(ref _autoStart, value); }

    /// <summary>任一配额跨过阈值时弹托盘气泡（仅跨过瞬间一次，不重复）。</summary>
    private bool _notifyQuotaEnabled = true;
    public bool NotifyQuotaEnabled { get => _notifyQuotaEnabled; set => Set(ref _notifyQuotaEnabled, value); }

    private int _notifyQuotaPercent = 90;
    public int NotifyQuotaPercent { get => _notifyQuotaPercent; set => Set(ref _notifyQuotaPercent, Math.Clamp(value, 50, 100)); }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsHorizontal => Layout == "horizontal";
}

/// <summary>
/// 全局颜色主题：Name 为预设 key（azure/emerald/violet/sunset/graphite）或 "custom"。
/// custom 时下面五个 hex 生效（可空，空则回落预设 azure 对应色）。
/// </summary>
public class ThemeConfig : ObservableObject
{
    private string _name = "azure";
    public string Name { get => _name; set => Set(ref _name, value); }

    private string? _accent;
    public string? Accent { get => _accent; set => Set(ref _accent, value); }

    private string? _normal;
    public string? Normal { get => _normal; set => Set(ref _normal, value); }

    private string? _near;
    public string? Near { get => _near; set => Set(ref _near, value); }

    private string? _ahead;
    public string? Ahead { get => _ahead; set => Set(ref _ahead, value); }

    private string? _critical;
    public string? Critical { get => _critical; set => Set(ref _critical, value); }
}

public class ServiceConfig : ObservableObject
{
    /// <summary>稳定唯一标识（GUID 字符串）：用量历史与上次成功数据按此关联，
    /// 编辑服务配置不会断开历史序列。旧配置可空，启动时自动补齐并持久化。</summary>
    private string? _id;
    public string? Id { get => _id; set => Set(ref _id, value); }

    private string _name = "";
    public string Name { get => _name; set => Set(ref _name, value); }

    /// <summary>历史遗留：旧版的服务级主题色。现由全局颜色主题（AppConfig.Theme）取代；
    /// 不再写入新 config.json（旧档含此字段也能正常读入忽略）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    private string _color = "#4F8CFF";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Color { get => _color; set => Set(ref _color, value); }

    private string _url = "";
    public string Url { get => _url; set => Set(ref _url, value); }

    private bool _enabled = true;
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    /// <summary>暂停该服务的抓取（不访问供应商）；界面倒计时/基准线照常更新。</summary>
    private bool _paused;
    public bool Paused { get => _paused; set => Set(ref _paused, value); }

    /// <summary>独立会话（同一供应商多账号）：开启后该服务使用独立的 WebView2 profile
    /// （独立 Cookie/登录态，需单独登录一次）；关闭则共享默认 profile（同域名只需登录一次）。</summary>
    private bool _isolatedSession;
    public bool IsolatedSession { get => _isolatedSession; set => Set(ref _isolatedSession, value); }

    /// <summary>页面加载完成后的额外等待秒数（SPA 异步渲染）。上限 120s，避免极端值长时间占用抓取锁。</summary>
    private double _extraWaitSeconds = 2;
    public double ExtraWaitSeconds { get => _extraWaitSeconds; set => Set(ref _extraWaitSeconds, Math.Clamp(value, 0, 120)); }

    /// <summary>可选：页面上命中该选择器即判定为未登录。</summary>
    private string? _loginIndicatorSelector;
    public string? LoginIndicatorSelector { get => _loginIndicatorSelector; set => Set(ref _loginIndicatorSelector, value); }

    /// <summary>可选：覆盖全局刷新间隔（分钟）。</summary>
    private int? _refreshIntervalMinutes;
    public int? RefreshIntervalMinutes { get => _refreshIntervalMinutes; set => Set(ref _refreshIntervalMinutes, value); }

    /// <summary>可选：订阅到期/自动续费信息所在页面。留空 = 在用量页面上查找；
    /// 信息在其他页面时填写（如智谱的套餐概览页、Codex 的 Billing 页）。</summary>
    private string? _subscriptionUrl;
    public string? SubscriptionUrl { get => _subscriptionUrl; set => Set(ref _subscriptionUrl, value); }

    public const long DefaultCreditsLimit = 62500;
    /// <summary>Codex Credits 上限（按服务配置），用于计算已用量与余额条比例。</summary>
    private long _creditsLimit = DefaultCreditsLimit;
    public long CreditsLimit { get => _creditsLimit; set => Set(ref _creditsLimit, Math.Max(1, value)); }

    private IList<QuotaRule> _rules = new List<QuotaRule>();
    public IList<QuotaRule> Rules { get => _rules; set => Set(ref _rules, value); }
}

public class QuotaRule : ObservableObject
{
    /// <summary>稳定标识（GUID 字符串）：历史序列按此关联，改标签后历史不断。
    /// 旧配置可空，启动时自动补齐并持久化。</summary>
    private string? _id;
    public string? Id { get => _id; set => Set(ref _id, value); }

    public const string TypePercent = "percent";
    public const string TypeFraction = "fraction";
    public const string DefaultPercentPattern = @"(\d+(?:\.\d+)?)\s*%";
    public const string DefaultFractionPattern = @"(\d+)\s*/\s*(\d+)";
    /// <summary>自动定位模式下未填重置正则时使用的默认识别
    /// （「重置时间：…」「…后重置/刷新」「将于…重置」「2026-07-23 15:42:00 重置」
    /// 「Resets in …」「Refreshes in …」）。</summary>
    public const string DefaultResetPattern =
        @"(?:(?:重置|刷新)(?:时间|日期)?[：:]|将于)\s*[^\n]{1,40}" +
        @"|Resets?\s+(?:in\s+)?(?:\d|[A-Za-z]{3})[^\n]{0,35}" +
        @"|Refresh(?:es)?\s+in\s+(?:\d|[A-Za-z]{3})[^\n]{0,35}" +
        @"|(?:\d+\s*(?:天|个?小时|时(?!间)|分钟|分)\s*){1,4}后(?:重置|刷新)" +
        @"|\d{1,2}\s*[-/月.]\s*\d{1,2}\s*日?(?:\s+\d{1,2}\s*[:：]\s*\d{2})?\s*后(?:重置|刷新)" +
        @"|\d{4}\s*[-/年.]\s*\d{1,2}\s*[-/月.]\s*\d{1,2}\s*日?[^\n]{0,20}?(?:重置|刷新)" +
        @"|当前时段暂无调用";

    private string _label = "";
    public string Label { get => _label; set => Set(ref _label, value); }

    /// <summary>可选。自动定位用的锚点文本，留空 = 用标签定位；
    /// 多语言页面可填多个别名，用 | 分隔（如「5 小时用量|5-hour usage」），命中任意一个即可。</summary>
    private string? _matchText;
    public string? MatchText { get => _matchText; set => Set(ref _matchText, value); }

    /// <summary>CSS 选择器（高级用法）；留空 = 自动定位模式，按「标签」文字在页面上定位数值所在区域。</summary>
    private string? _selector;
    public string? Selector { get => _selector; set => Set(ref _selector, value); }

    private string _pattern = DefaultPercentPattern;
    public string Pattern { get => _pattern; set => Set(ref _pattern, value); }

    /// <summary>percent 百分比 / fraction 已用与总量。</summary>
    private string _type = TypePercent;
    public string Type { get => _type; set => Set(ref _type, value); }

    /// <summary>percent 类型下，页面数值为「剩余」百分比时开启：显示为 100 - 值（如 73% remaining → 已用 27%）。</summary>
    private bool _invert;
    public bool Invert { get => _invert; set => Set(ref _invert, value); }

    private string? _resetSelector;
    public string? ResetSelector { get => _resetSelector; set => Set(ref _resetSelector, value); }

    private string? _resetPattern;
    public string? ResetPattern { get => _resetPattern; set => Set(ref _resetPattern, value); }
}

public enum ScrapeStatus { Ok, NeedLogin, Error }

/// <summary>订阅信息：方案、到期时间与自动续费状态（页面智能扫描，无需配置规则）。</summary>
public class SubscriptionInfo
{
    /// <summary>页面显示的当前方案，如 ChatGPT Free；null = 未识别。</summary>
    public string? PlanName;
    // DateTimeOffset 保留时区信息：lastgood 跨机器/时区还原后到期天数计算仍正确
    public DateTimeOffset? ExpireAt;
    /// <summary>true 开 / false 关 / null 未识别。</summary>
    public bool? AutoRenew;
}

/// <summary>赠送的用量重置次数（Codex「Usage limit resets」、智谱「用量重置额度」）：
/// 使用后可立即重置周/5 小时额度；每条次数有独立有效期，过期作废。</summary>
public class BonusReset
{
    /// <summary>适用范围标签（页面原文，如「Full reset」「周额度」）；空 = 页面未区分范围。</summary>
    public string Scope = "";
    /// <summary>可用次数。</summary>
    public int Count = 1;
    /// <summary>有效期截止时间；null = 页面未显示（如智谱需打开「重置管理」弹层才看得到，弹层也缺失时）。</summary>
    public DateTimeOffset? ExpireAt;
    /// <summary>有效期原文（统一格式关闭时回退展示）。</summary>
    public string? RawText;
}

/// <summary>Codex Credits 余额；条形的上限来自所属服务的 CreditsLimit 配置。</summary>
public class CreditBalanceInfo
{
    public long Balance;
    public bool? AutoReload;
    public DateTimeOffset FetchedAt;
    [System.Text.Json.Serialization.JsonIgnore]
    public List<CreditUsageEntry> History = new();
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HistoryComplete;
}

public class RuleResult
{
    public string Label = "";
    public double? Percent;
    public string? Detail;
    public string? ResetText;
    /// <summary>抓取时解析出的绝对重置时间（本地时间），用于统一格式化与剩余时间计算。</summary>
    public DateTime? ResetAt;
    public string? RawText;
    public string? Error;
}

public class ServiceScrapeResult
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ServiceConfig Service = new();
    public ScrapeStatus Status = ScrapeStatus.Ok;
    public string? ErrorMessage;
    /// <summary>失败原因可能是未登录，卡片上同样给出「去登录」按钮。</summary>
    public bool SuggestLogin;
    public List<RuleResult> Rules = new();
    public SubscriptionInfo? Subscription;
    public DateTimeOffset? SubscriptionFetchedAt;
    /// <summary>赠送的用量重置次数（Codex/智谱；无此功能的供应商为空列表）。</summary>
    public List<BonusReset> BonusResets = new();
    public CreditBalanceInfo? Credits;
    public DateTimeOffset Time = DateTimeOffset.Now;

    /// <summary>陈旧数据回退：非 null 表示本结果是「上次成功数据 + 本次刷新失败」的合成视图，
    /// 值为本次失败的错误信息（卡片警告行 tooltip 完整展示）。不参与持久化。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? StaleError;
    /// <summary>启动时从 lastgood.json 恢复的陈旧数据（措辞为「上次会话数据」，不声称刷新失败）。不参与持久化。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool StaleFromDisk;
}
