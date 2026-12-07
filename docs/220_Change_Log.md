# Change Log

## [20261207] Release v1.8.7
- **類型**：Release
- **影響範圍**：assembly/file/package versions, bilingual README, release notes, local and GitHub Windows x64 assets
- **內容**：Ship ChatGPT Free account identification as v1.8.7. Updated all application version fields to 1.8.7.0, moved README downloads and what's-new sections to the new release, and documented the Usage plan scan, Billing merge, amber badge, persistence, and validation coverage.
- **關聯文件**：`app/AIQuotaMonitor.csproj`, `app/ScrapeEngine.cs`, `app/Models.cs`, `app/ServiceCard.xaml`, `app/ServiceCard.xaml.cs`, `README.md`, `README.en.md`, `docs/releases/v1.8.7.md`, `docs/220_Change_Log.md`, `publish/`, `publish_stage/`
- **操作人**：Kimi

## [20261207] Identify ChatGPT Free accounts
- **類型**：Feature
- **影響範圍**：ChatGPT Usage plan scanning, Usage/Billing subscription merge, service-card badge, localization, regression/DOM/screenshot tests
- **內容**：Read the current ChatGPT plan from the Usage page's Your plan section and preserve it while merging Billing expiry and renewal data. Show an amber Free badge with a localized explanation for ChatGPT Free accounts, keep paid cards unchanged, and retain the plan through subscription caching and last-good snapshots.
- **關聯文件**：`app/ScrapeEngine.cs`, `app/Models.cs`, `app/ServiceCard.xaml`, `app/ServiceCard.xaml.cs`, `app/I18n.cs`, `app/ChatGptDomSmoke.cs`, `app/TestShot.cs`, `tests/AIQuotaMonitor.RegressionTests/ServiceCardPlanTests.cs`, `tests/AIQuotaMonitor.RegressionTests/Program.cs`
- **操作人**：Kimi

## [20261207] Release v1.8.6
- **類型**：Release
- **影響範圍**：assembly/file/package versions, bilingual README, release notes, local and GitHub Windows x64 assets
- **內容**：Ship the automatic-refresh recovery fix as v1.8.6. Updated all application version fields to 1.8.6.0, moved README downloads and what's-new sections to the new release, and documented the overall scrape timeout, browser-session recovery, visible stale-data errors, and cookie-persistence changes.
- **關聯文件**：`app/AIQuotaMonitor.csproj`, `app/ScrapeRecovery.cs`, `app/MainWindow.xaml.cs`, `app/CookieStore.cs`, `README.md`, `README.en.md`, `docs/releases/v1.8.6.md`, `docs/220_Change_Log.md`, `publish/`, `publish_stage/`
- **操作人**：Kimi

## [20261207] Recover automatic refresh after a hung scrape
- **類型**：Bug Fix
- **影響範圍**：refresh queue, overall scrape timeout, WebView2 session recovery, cookie persistence, regression tests
- **內容**：Bound the complete per-service scrape rather than only navigation. A hung WebView2 or Codex Credits operation is canceled and its browser engine replaced, then the queue continues with subsequent services and shows a stale-data error for the affected card. Cookie saves support cancellation and unique atomic-write temporary files so late work cannot block the replacement engine through a global lock.
- **關聯文件**：`app/ScrapeRecovery.cs`, `app/MainWindow.xaml.cs`, `app/ScrapeEngine.cs`, `app/CookieStore.cs`, `app/I18n.cs`, `tests/AIQuotaMonitor.RegressionTests/RefreshRecoveryTests.cs`, `tests/AIQuotaMonitor.RegressionTests/Program.cs`
- **操作人**：Kimi

## [20261113] Release v1.8.4
- **類型**：Release
- **影響範圍**：assembly/file/package versions, bilingual README, release notes, local and GitHub Windows x64 assets
- **內容**：Ship complete Codex Credit daily history and the duplication/pagination fix as v1.8.4. This includes the previously unreleased v1.8.3 daily-history UI. Updated all application version fields to 1.8.4.0, moved README downloads and what's-new sections to the new release, and published the self-contained executable, ZIP package, checksums, and release notes.
- **關聯文件**：`app/AIQuotaMonitor.csproj`, `README.md`, `README.en.md`, `docs/releases/v1.8.4.md`, `docs/220_Change_Log.md`, `publish/`, `publish_stage/`
- **操作人**：Kimi

## [20261113] Fix Codex Credit history duplication and pagination
- **類型**：Bug Fix
- **影響範圍**：ChatGPT Credit history DOM scanning, pagination, per-service persistence, regression/DOM tests, documentation
- **內容**：Deduplicate repeated captures of the same history container instead of assigning new occurrence keys and tripling daily totals. Traverse the history section's Next button across pages, preserve legitimate identical events, and replace the local snapshot only after a complete crawl so v1.8.3 triplicated records are repaired automatically; partial crawls retain incremental merge behavior. Added screenshot-derived daily-total and legacy-repair coverage.
- **關聯文件**：`app/ScrapeEngine.cs`, `app/CreditHistory.cs`, `app/Models.cs`, `app/MainWindow.xaml.cs`, `app/ChatGptDomSmoke.cs`, `tests/AIQuotaMonitor.RegressionTests/Program.cs`, `docs/200_Functional_Requirements.md`, `docs/400_Function_List.md`, `README.md`, `README.en.md`
- **操作人**：Kimi

## [20261113] Release v1.8.3
- **類型**：Release
- **影響範圍**：assembly/file/package versions, bilingual README, release notes, local and staged GitHub Windows x64 assets
- **內容**：Ship Codex Credit daily usage history as v1.8.3. Updated all application version fields to 1.8.3.0 and moved README downloads and what's-new sections to the new release. Generated the local executable/package and staged GitHub executable; no remote release was created.
- **關聯文件**：`app/AIQuotaMonitor.csproj`, `README.md`, `README.en.md`, `docs/releases/v1.8.3.md`, `docs/220_Change_Log.md`, `publish/`, `publish_stage/`
- **操作人**：Kimi

## [20261113] Add Codex Credit daily usage history
- **類型**：Feature
- **影響範圍**：ChatGPT Usage scraping, local Credit history persistence, service-card interactions, daily chart window, regression/DOM tests, documentation
- **內容**：Merge visible Credit usage entries into per-service local history without duplicating known entries. Show the earliest known record date and a non-zero seven-day hover summary; clicking opens a daily green bar chart with a default 30-day range and adjustable dates. Opening the chart refreshes the service to merge new entries.
- **關聯文件**：`app/ScrapeEngine.cs`, `app/CreditHistory.cs`, `app/CreditHistoryWindow.xaml`, `app/CreditHistoryWindow.xaml.cs`, `app/ServiceCard.xaml.cs`, `app/MainWindow.xaml.cs`, `tests/AIQuotaMonitor.RegressionTests/`, `docs/200_Functional_Requirements.md`, `docs/400_Function_List.md`
- **操作人**：Kimi

## [20261111] Release v1.8.2
- **類型**：Release
- **影響範圍**：assembly/file/package versions, bilingual README, release notes, local and GitHub Windows x64 assets
- **內容**：Ship per-service configurable Credits limits as v1.8.2. Updated all application version fields to 1.8.2.0 and moved README downloads and what's-new sections to the new release. Publish both the local executable/package and GitHub Release assets.
- **關聯文件**：`app/AIQuotaMonitor.csproj`, `README.md`, `README.en.md`, `docs/releases/v1.8.2.md`, `docs/220_Change_Log.md`
- **操作人**：Kimi

## [20261111] Make Codex Credits limit configurable
- **類型**：Feature
- **影響範圍**：per-service configuration, service settings UI, Credits card calculations, regression tests, bilingual documentation
- **內容**：Replace the local highest-balance reference with a per-service Credits limit defaulting to 62500. The numeric field is placed below Subscription URL in Service settings and appears only for ChatGPT/Codex usage URLs, including legacy hash routes. Saving immediately recalculates consumption and bar ratio; balances above the limit fill the bar without negative consumption. Added default/custom serialization, save/visibility, immediate card recalculation, and above-limit regression coverage.
- **關聯文件**：`app/Models.cs`, `app/SettingsWindow.xaml`, `app/SettingsWindow.xaml.cs`, `app/ServiceCard.xaml.cs`, `app/MainWindow.xaml.cs`, `tests/AIQuotaMonitor.RegressionTests/`, `README.md`, `README.en.md`, `docs/200_Functional_Requirements.md`, `docs/400_Function_List.md`
- **操作人**：Kimi

## [20261111] Release v1.8.1
- **類型**：Release
- **影響範圍**：assembly/file/package versions, bilingual README, release notes, Windows x64 self-contained package
- **內容**：Ship the legacy ChatGPT hash Usage URL compatibility fix as v1.8.1 so existing Codex configurations display Credits without migration. Updated all application version fields to 1.8.1.0 and moved README downloads and what's-new sections to the hotfix release.
- **關聯文件**：`app/AIQuotaMonitor.csproj`, `app/ScrapeEngine.cs`, `README.md`, `README.en.md`, `docs/releases/v1.8.1.md`, `docs/220_Change_Log.md`
- **操作人**：Kimi

## [20261111] Enable Credits on legacy ChatGPT usage URLs
- **類型**：Bugfix
- **影響範圍**：ChatGPT usage URL detection, Credits/Billing scan gate, regression tests, bilingual README
- **內容**：v1.8.0 only enabled Credits for `/settings/usage` and `/codex/settings/usage`, so existing services using `https://chatgpt.com/#settings/Usage` silently skipped the scan. URL detection now accepts the legacy hash route (including query text and case variants) while still rejecting unrelated hosts and pages; automatic Billing detection benefits from the same fix. No configuration migration is required.
- **關聯文件**：`app/ScrapeEngine.cs`, `tests/AIQuotaMonitor.RegressionTests/Program.cs`, `README.md`, `README.en.md`, `docs/200_Functional_Requirements.md`
- **操作人**：Kimi

## [20261111] Release v1.8.0
- **類型**：Release
- **影響範圍**：assembly/file/package versions, bilingual README, release notes, Windows x64 self-contained package
- **內容**：Ship Codex Credits monitoring as v1.8.0. Updated all application version fields to 1.8.0.0, moved both README download links and what's-new sections to v1.8.0, and documented upgrade and validation results in the new release notes.
- **關聯文件**：`app/AIQuotaMonitor.csproj`, `README.md`, `README.en.md`, `docs/releases/v1.8.0.md`, `docs/220_Change_Log.md`
- **操作人**：Kimi

## [20261111] Add Codex Credits monitoring
- **類型**：Feature
- **影響範圍**：ChatGPT Usage scraping, credits result model and persistence, service-card UI, regression/DOM tests, documentation
- **內容**：Codex cards now show Credits directly below weekly usage: current balance, consumption from the locally persisted highest balance, and automatic-reload state. The bar uses that local high rather than inventing an official total, rises after reloads/grants, and retains the prior snapshot if the best-effort scan fails. Added balance/switch parsing and placement tests plus WebView2 fixtures for delayed rendering, open shadow roots, Chinese text, and exclusion of credit-history entries.
- **關聯文件**：`app/ScrapeEngine.cs`, `app/Models.cs`, `app/MainWindow.xaml.cs`, `app/ServiceCard.xaml.cs`, `tests/AIQuotaMonitor.RegressionTests/`, `docs/200_Functional_Requirements.md`, `docs/400_Function_List.md`
- **操作人**：Kimi

## [20260922] README what's-new updated for v1.7.1
- **類型**：Docs
- **影響範圍**：README.md, README.en.md
- **內容**：What's-new sections now cover v1.7.1 (acrylic black-patch fix and haze removal), keeping a pointer to the v1.7.0 highlights; main fast-forwarded so the GitHub repo page shows the current README.
- **關聯文件**：`README.md`, `README.en.md`
- **操作人**：Kimi

## [20260922] Release v1.7.1
- **類型**：Bugfix
- **影響範圍**：widget backdrop rendering (transparency), release documentation
- **內容**：Ship the Acrylic transparency fix (transparent render-target clear + post-first-render reapply) and the ACCENT-based acrylic (no luminosity haze, blur persists unfocused) as v1.7.1.
- **關聯文件**：`docs/releases/v1.7.1.md`, `docs/220_Change_Log.md`
- **操作人**：Kimi

## [20260922] Fix widget backdrop black patches and acrylic haze
- **類型**：Bugfix
- **影響範圍**：widget window backdrop (app/Backdrop.cs)
- **內容**：WPF clears the render target with the opaque HwndTarget.BackgroundColor before drawing, so with a DWM backdrop the window started fully black and every partial redraw (card refresh, button hover, wheel zoom) painted its dirty region opaque black until the whole window was black; only a cross-monitor drag (DPI change → backdrop reapply) recovered. The clear color is now transparent and the backdrop is reapplied after the first frame. The widget Acrylic also moved from the system backdrop (fixed luminosity blend = milky haze, degrades to a flat gray when unfocused) to the ACCENT acrylic API — pure blur plus a minimal custom tint, darkening stays with the user-configurable XAML tint; falls back to the system backdrop if the API is unavailable.
- **關聯文件**：`docs/releases/v1.7.1.md`
- **操作人**：Kimi

## [20260906] Show version in the widget title bar
- **類型**：Feature
- **影響範圍**：widget title bar
- **內容**：The widget title bar shows the running version as dim gray text beside the title (from AssemblyVersion, e.g. `v1.7.0`), so the running build is identifiable without opening file properties.
- **關聯文件**：`README.md`, `README.en.md`, `docs/releases/v1.7.0.md`
- **操作人**：Claude

## [20260906] Release v1.7.0
- **類型**：Feature
- **影響範圍**：widget window visibility, taskbar slot, tray interaction, settings UI, i18n, release documentation
- **內容**：Ship taskbar presence (default-on "Show in taskbar" setting) and always-summon tray click as v1.7.0.
- **關聯文件**：`README.md`, `README.en.md`, `docs/releases/v1.7.0.md`
- **操作人**：Claude

## [20260906] Taskbar presence and one-click tray summoning
- **類型**：Feature
- **影響範圍**：widget window visibility (taskbar slot, tray click), settings UI, i18n, documentation
- **內容**：The widget now takes a taskbar slot while visible (default on, "Show in taskbar" setting) so a covered window is one taskbar click away; hiding to tray removes the slot. Tray left click becomes an always-summon action — show if hidden and raise to front in every case, including non-topmost windows (the old double-click toggle never raised them); it never hides, since tray-click focus state is unreliable on Win11. The tray menu's show/hide item stays a literal toggle. (NotifyIcon gotcha: its MouseClick raises MouseEventArgs.Clicks=0 always, so click-count guards must not be used.)
- **關聯文件**：`README.md`, `README.en.md`, `docs/200_Functional_Requirements.md`, `docs/400_Function_List.md`
- **操作人**：Claude

## [20260905] Release v1.6.1 — navigation timeout probes page reality
- **類型**：Bugfix
- **影響範圍**：navigation timeout handling, settings test-scrape output, regression tests, release documentation
- **內容**：On page-load timeout the scraper now probes the page before failing — heavy SPAs (e.g. ChatGPT in a fresh isolated profile) often render content long before the load event fires, so a timed-out navigation with real content continues scraping instead of erroring. Test scrape no longer prints a misleading "no rules configured" line on failure.
- **關聯文件**：`docs/releases/v1.6.1.md`, `docs/220_Change_Log.md`
- **操作人**：Kimi

## [20260905] Release v1.6.0
- **類型**：Feature
- **影響範圍**：session isolation, bonus-reset scraping, card display, settings UI, reset-time parsing, regression tests, release documentation
- **內容**：Ship per-service isolated sessions for multi-account monitoring and Codex/GLM bonus usage-reset display as v1.6.0.
- **關聯文件**：`README.md`, `README.en.md`, `docs/releases/v1.6.0.md`, `docs/200_Functional_Requirements.md`, `docs/400_Function_List.md`
- **操作人**：Kimi

## [20260905] Multi-account sessions and bonus usage-reset display
- **類型**：Feature
- **影響範圍**：session isolation (per-service WebView2 profiles), bonus-reset scraping (Codex/GLM), card display, settings UI, reset-time parsing, regression tests, documentation
- **內容**：Services can enable an "isolated session" (own WebView2 profile + encrypted cookie store keyed by service id) so multiple accounts at the same provider show their own quotas; the login window uses the same session as the scraper. Bonus usage resets are now scraped and shown: Codex "Usage limit resets" entries with their per-entry expiry, and GLM "用量重置额度" counts with expiry read from the "重置管理" dialog (opened and closed automatically, best-effort). Cards show total count plus earliest expiry with a 24-hour warning color; expired entries are hidden. Added explicit English month-name date parsing ("Oct 4, 9:57 AM") after BCL TryParse proved unreliable for that shape.
- **關聯文件**：`README.md`, `README.en.md`, `docs/200_Functional_Requirements.md`, `docs/400_Function_List.md`
- **操作人**：Kimi

## [20260902] Auto-convert remaining-labeled quota values to used
- **類型**：Bugfix
- **影響範圍**：quota parsing (percent type), auto-extract script payload, settings tooltips, regression tests, documentation
- **內容**：ChatGPT's Usage page switched from "X% used" to "X% left"; the scraper now detects remaining wording (`left`/`remaining`/`剩余`/`avail`) adjacent to the parsed percent and converts it to used (100 − x). The manual Invert toggle combines as at most one conversion (OR), never double. Selector-mode rules fall back to the container text. Fraction-type rules are unaffected.
- **關聯文件**：`README.md`, `README.en.md`, `docs/200_Functional_Requirements.md`, `docs/400_Function_List.md`
- **操作人**：Claude

## [20260825] Release v1.5.0
- **類型**：Feature
- **影響範圍**：desktop UI, quota parsing, WebView2 session persistence, shutdown lifecycle, regression tests, release documentation
- **內容**：Ship reliable encrypted session persistence, Volcengine Coding Plan refresh timing, shared 5-hour idle hints, refined Acrylic tint and pin control, and bounded shutdown behavior as v1.5.0.
- **關聯文件**：`README.md`, `README.en.md`, `docs/releases/v1.5.0.md`, `docs/200_Functional_Requirements.md`, `docs/400_Function_List.md`, `docs/verify/20260825-session-and-volc-reset.md`
- **操作人**：Codex

## [20260825] Generalize the idle hint to all 5-hour quotas
- **類型**：Feature
- **影響範圍**：quota result decoration, window-label inference, regression tests, documentation
- **內容**：Show the first-use timer hint for any unused 5-hour quota with no reset information, while preserving real countdowns and excluding longer windows; recognize hyphenated English labels such as `5-hour`.
- **關聯文件**：`README.md`, `README.en.md`, `docs/200_Functional_Requirements.md`, `docs/400_Function_List.md`
- **操作人**：Codex

## [20260825] Restore Volcengine reset timing and strengthen session persistence
- **類型**：Bugfix
- **影響範圍**：quota parsing, WebView2 authentication persistence, regression tests, documentation
- **內容**：Recognize Volcengine Coding Plan `后刷新` countdowns and compact `时` durations; explain idle current sessions without inventing a timestamp; persist encrypted cookies on all scrape outcomes, login close, and graceful exit using atomic replacement.
- **關聯文件**：`README.md`, `README.en.md`, `docs/200_Functional_Requirements.md`, `docs/400_Function_List.md`
- **操作人**：Codex
