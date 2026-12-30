using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SparkDesk.Services;

namespace SparkDesk;

/// <summary>
/// Native WPF shell. It owns the single account slot, the 4-hour scheduler,
/// last-known good snapshot and all state transitions shown in the UI.
/// </summary>
public partial class MainWindow : Window
{
    private static readonly HttpClient AvatarHttpClient = new() { Timeout = TimeSpan.FromSeconds(12) };

    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromMilliseconds(3600) };
    private readonly AppPaths _paths;
    private readonly AppLog _log;
    private readonly SparkStateStore _store;
    private readonly AutoCareStore _autoCareStore;
    private readonly bool _syncNowRequested;
    private bool _isLoggedIn;
    private bool _isFilled;
    private bool _isApplyingNavigation;
    private bool _startupInitialized;
    private bool _captureInProgress;
    private bool _manualSendInProgress;
    private bool _autoCareRunActive;
    private bool _sessionExpired;
    private Rect _restoreBounds;
    private AccountProfile? _account;
    private SparkSnapshot? _snapshot;

    public string ActivePage { get; private set; } = "sparks";
    public bool IsLoggedIn => _isLoggedIn;

    public MainWindow() : this(Array.Empty<string>())
    {
    }

    public MainWindow(string[] args)
    {
        _paths = new AppPaths(ReadArgument(args, "--data-dir"));
        var themes = new ThemeManager(_paths);
        InitializeComponent();
        SettingsPage.Initialize(themes, ShowToast);
        themes.PaletteChanged += () =>
        {
            // Rows built in code hold brush values. Rebind from memory only.
            SparksPage.SetSnapshot(_snapshot);
            RenewPage.RefreshPreview();
        };
        Activated += (_, _) => themes.RefreshSystemTheme();
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source)
            {
                source.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    const int WM_SETTINGCHANGE = 0x001A;
                    if (msg == WM_SETTINGCHANGE)
                        Dispatcher.InvokeAsync(themes.RefreshSystemTheme);
                    return IntPtr.Zero;
                });
            }
        };

        _log = new AppLog(_paths.LogPath);
        _store = new SparkStateStore(_paths, _log);
        _autoCareStore = new AutoCareStore(_paths, _log);
        _syncNowRequested = args.Any(a => string.Equals(a, "--sync-now", StringComparison.OrdinalIgnoreCase));
        RenewPage.Notify += ShowToast;
        RenewPage.AutoCarePolicyChanged += OnAutoCarePolicyChanged;
        RenewPage.ManualSendRequested += OnManualSendRequested;
        RenewPage.Initialize(_paths, _log);

        _toastTimer.Tick += ToastTimer_Tick;
        Loaded += MainWindow_Loaded;

        var logout = new MenuItem { Header = "退出登录" };
        logout.Click += Logout_Click;
        MemberAccountButton.ContextMenu = new ContextMenu { Items = { logout } };

        SelectPage("sparks", updateNavigation: true);
    }

    private static string? ReadArgument(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupInitialized) return;
        _startupInitialized = true;

        _account = _store.LoadAccount();
        _snapshot = _store.LoadSnapshot();
        _log.Info($"app-start savedAccount={_account is not null} savedSnapshot={_snapshot is not null}");
        NormalizeInterruptedAutoCareState();

        if (_account is not null)
        {
            _isLoggedIn = true;
            ApplyAccountVisual(_account);
            SetAccountState(true);
            LoadLocalAvatarIfPresent();
            SparksPage.SetSnapshot(_snapshot);
            // One startup refresh only. The automatic run below reuses this
            // fresh in-memory snapshot for every recipient, then performs one
            // ignored post-run refresh.
            var refreshed = await RunBackgroundCaptureAsync();
            if (refreshed) await MaybeRunAutoCareAsync(stateAlreadyFresh: true);
        }
        else
        {
            _isLoggedIn = false;
            SetAccountState(false);
            SparksPage.SetSnapshot(null);
        }
        RenewPage.UpdateContext(_snapshot, _isLoggedIn);
        if (_account is null) UpdateCadenceText();
    }

    /// <summary>Guest ↔ member presentation for the single account slot.</summary>
    public void SetAccountState(bool loggedIn)
    {
        _isLoggedIn = loggedIn;
        GuestLoginButton.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
        MemberAccountButton.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        SparksPage.SetLoggedIn(loggedIn);
        RenewPage.UpdateContext(_snapshot, loggedIn);
    }

    public void SelectPage(string page, bool updateNavigation = true)
    {
        if (page is not ("sparks" or "renew" or "settings")) page = "sparks";
        ActivePage = page;
        _isApplyingNavigation = true;
        if (updateNavigation)
        {
            NavSparks.IsChecked = page == "sparks";
            NavRenew.IsChecked = page == "renew";
            NavSettings.IsChecked = page == "settings";
        }
        SparksPage.Visibility = page == "sparks" ? Visibility.Visible : Visibility.Collapsed;
        RenewPage.Visibility = page == "renew" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        _isApplyingNavigation = false;
        if (page == "renew") RenewPage.UpdateContext(_snapshot, _isLoggedIn);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_isApplyingNavigation || !IsLoaded) return;
        if (ReferenceEquals(sender, NavSparks)) SelectPage("sparks", updateNavigation: false);
        else if (ReferenceEquals(sender, NavRenew)) SelectPage("renew", updateNavigation: false);
        else if (ReferenceEquals(sender, NavSettings)) SelectPage("settings", updateNavigation: false);
    }

    // ---------------------------------------------------------------------
    // Real login + capture orchestration
    // ---------------------------------------------------------------------

    private void LoginPlaceholder_Click(object sender, RoutedEventArgs e)
    {
        BeginInteractiveLogin();
    }

    public async void BeginInteractiveLogin()
    {
        if (_captureInProgress || _manualSendInProgress || _autoCareRunActive)
        {
            ShowToast("正在处理账号会话，请稍候。");
            return;
        }
        _captureInProgress = true;
        UpdateCadenceText();
        _log.Info("interactive-login-requested");
        var session = new DouyinBrowserSession(_paths, _log, interactive: true);
        try
        {
            session.Show();
            var outcome = await session.Completion;
            ApplyOutcome(outcome, interactive: true);
        }
        catch (Exception ex)
        {
            _log.Info($"interactive-login-exception type={ex.GetType().Name}");
            ShowToast("登录过程中出现异常，请稍后重试。");
        }
        finally
        {
            _captureInProgress = false;
            UpdateCadenceText();
        }
    }

    private void AccountPlaceholder_Click(object sender, RoutedEventArgs e)
    {
        if (_sessionExpired && !_captureInProgress)
        {
            BeginInteractiveLogin();
            return;
        }
        ShowToast("账号已连接。火花状态在启动时同步一次，自动发送完成后复核一次。右键可退出登录。");
    }

    private async void OnManualSendRequested(ManualSendRequest request)
    {
        if (_captureInProgress || _manualSendInProgress || _autoCareRunActive)
        {
            ShowToast("正在处理会话任务，请稍候。");
            return;
        }
        if (!_isLoggedIn || _sessionExpired)
        {
            ShowToast("请先重新登录账号，再进行手动确认发送。");
            return;
        }
        var policy = _autoCareStore.LoadOrCreatePolicy();
        if (!policy.Templates.Contains(request.Content, StringComparer.Ordinal))
        {
            ShowToast("该文案不在已批准模板中，已拒绝发送。");
            return;
        }
        var today = DateTimeOffset.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var ledger = _autoCareStore.LoadLedger();
        if (ledger.Entries.Any(e => e.Date == today && e.ConversationId == request.ConversationId && AutoCareActionStatus.OccupiesDailySlot(e.Status)))
        {
            ShowToast("今日账本已占用该好友名额，不会重复发送。");
            RenewPage.UpdateContext(_snapshot, _isLoggedIn);
            return;
        }
        var confirmation = $"请再次确认本次真实发送：\n\n收件人：{request.DisplayName}\n发送内容：{request.Content}\n\n本次只会向这一位好友发送一次，并写入今日幂等账本；发送后无法撤回。";
        if (MessageBox.Show(this, confirmation, "A2 · 确认发送", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            ShowToast("已取消手动发送，没有向好友发出消息。");
            return;
        }

        _manualSendInProgress = true;
        var entry = ledger.Entries.FirstOrDefault(e => e.Date == today && e.ConversationId == request.ConversationId);
        if (entry is null)
        {
            entry = new AutoCareLedgerEntry { Date = today, ConversationId = request.ConversationId };
            ledger.Entries.Add(entry);
        }
        entry.Status = AutoCareActionStatus.Sending;
        entry.Content = request.Content;
        entry.Detail = "用户已在确认对话框中明确同意，等待官方回执。";
        entry.ServerMessageId = null;
        entry.UpdatedAt = DateTimeOffset.Now;
        _autoCareStore.SaveLedger(ledger);
        _log.Info("manual-send-ledger-sending");
        RenewPage.UpdateContext(_snapshot, _isLoggedIn);

        DouyinSendSession? session = null;
        try
        {
            session = new DouyinSendSession(_paths, _log, request.DisplayName, request.Content);
            session.Show();
            var result = await session.Completion.WaitAsync(TimeSpan.FromSeconds(68));
            ledger = _autoCareStore.LoadLedger();
            entry = ledger.Entries.First(e => e.Date == today && e.ConversationId == request.ConversationId);
            entry.UpdatedAt = DateTimeOffset.Now;
            if (result.Confirmed)
            {
                entry.Status = AutoCareActionStatus.Confirmed;
                entry.ServerMessageId = result.ServerMessageId;
                entry.Detail = $"官方回执 HTTP {result.HttpResponseStatus}，业务 status_code={result.BusinessStatusCode}，编辑器已清空。";
                ShowToast($"发送成功并已确认：{request.DisplayName}，今日不会重复发送。");
            }
            else if (result.Uncertain)
            {
                entry.Status = AutoCareActionStatus.Uncertain;
                entry.Detail = result.Error ?? "发送结果不明，已占用今日名额，禁止自动重发。";
                ShowToast("发送结果不明，已占用今日名额并暂停重试，请人工核对。");
            }
            else
            {
                entry.Status = AutoCareActionStatus.Failed;
                entry.Detail = result.Error ?? "发送前中止，未占用今日名额。";
                ShowToast(result.Error ?? "发送未完成，未占用今日名额。");
            }
            _autoCareStore.SaveLedger(ledger);
            _log.Info($"manual-send-recorded status={entry.Status} http={result.HttpResponseStatus} business={result.BusinessStatusCode}");
        }
        catch (TimeoutException)
        {
            try { session?.Close(); } catch { }
            MarkManualSendUncertain(today, request.ConversationId, "发送执行超时，结果不明，已占用名额，请人工核对。");
            ShowToast("发送执行超时，结果不明，已占用今日名额，请人工核对。");
        }
        catch (Exception ex)
        {
            _log.Info($"manual-send-exception type={ex.GetType().Name}");
            MarkManualSendUncertain(today, request.ConversationId, "发送执行出现异常，结果不明，已占用名额，请人工核对。");
            ShowToast("发送执行出现异常，结果不明，已占用今日名额，请人工核对。");
        }
        finally
        {
            _manualSendInProgress = false;
            UpdateCadenceText();
            RenewPage.UpdateContext(_snapshot, _isLoggedIn);
        }
    }

    private void MarkManualSendUncertain(string date, string conversationId, string detail)
    {
        var ledger = _autoCareStore.LoadLedger();
        var entry = ledger.Entries.FirstOrDefault(e => e.Date == date && e.ConversationId == conversationId);
        if (entry is null)
        {
            entry = new AutoCareLedgerEntry { Date = date, ConversationId = conversationId, Content = "" };
            ledger.Entries.Add(entry);
        }
        entry.Status = AutoCareActionStatus.Uncertain;
        entry.Detail = detail;
        entry.UpdatedAt = DateTimeOffset.Now;
        _autoCareStore.SaveLedger(ledger);
    }

    private void NormalizeInterruptedAutoCareState()
    {
        try
        {
            var ledger = _autoCareStore.LoadLedger();
            var changed = false;
            foreach (var entry in ledger.Entries.Where(e => e.Status == AutoCareActionStatus.Sending))
            {
                entry.Status = AutoCareActionStatus.Uncertain;
                entry.Detail = "上次运行在发送过程中中断，结果不明，已占用当日名额，禁止自动重发。";
                entry.UpdatedAt = DateTimeOffset.Now;
                changed = true;
            }
            if (ledger.LastAutoRunStatus == "running")
            {
                ledger.LastAutoRunStatus = "interrupted";
                ledger.LastAutoRunDetail = "上次自动执行被中断，已暂停今日后续任务，请人工核对账本。";
                changed = true;
            }
            if (changed)
            {
                _autoCareStore.SaveLedger(ledger);
                _log.Info("autocare-interrupted-state-normalized");
            }
        }
        catch (Exception ex)
        {
            _log.Info($"autocare-normalize-error type={ex.GetType().Name}");
        }
    }

    private async Task<bool> MaybeRunAutoCareAsync(bool stateAlreadyFresh = false)
    {
        if (!_isLoggedIn || _sessionExpired || _captureInProgress || _manualSendInProgress || _autoCareRunActive) return false;
        var policy = _autoCareStore.LoadOrCreatePolicy();
        if (!policy.IsEnabled) return false;
        var now = DateTimeOffset.Now;
        var today = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var ledger = _autoCareStore.LoadLedger();
        var templates = policy.Templates.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (templates.Count == 0 || _snapshot is null) return false;
        var occupiedIds = ledger.Entries
            .Where(e => e.Date == today && AutoCareActionStatus.OccupiesDailySlot(e.Status))
            .Select(e => e.ConversationId)
            .ToHashSet(StringComparer.Ordinal);
        // Per-friend daily ledger is the idempotency boundary. Reopening the
        // program finds every already-confirmed/uncertain friend occupied and
        // will not open a sending session for them. Skipped/pre-click failures
        // did not occupy a slot and may be attempted again on a later launch.
        if (!_snapshot.Rows.Any(r => r.HasSpark && !occupiedIds.Contains(r.ConversationId))) return false;
        if (!stateAlreadyFresh)
        {
            var refreshed = await RunBackgroundCaptureAsync();
            if (!refreshed || _snapshot is null || _sessionExpired)
            {
                ledger.LastAutoRunDate = today;
                ledger.LastAutoRunAt = DateTimeOffset.Now;
                ledger.LastAutoRunStatus = "paused_precheck";
                ledger.LastAutoRunDetail = "启动刷新失败，未在旧快照上自动发送。";
                _autoCareStore.SaveLedger(ledger);
                ShowToast("自动续火花未执行：本次启动刷新失败，未在旧快照上发送。");
                return true;
            }
        }
        await RunAutoCareAsync(policy, today);
        return true;
    }

    private async void OnAutoCarePolicyChanged()
    {
        if (_isLoggedIn && !_sessionExpired) await MaybeRunAutoCareAsync(stateAlreadyFresh: false);
    }

    private async Task RunAutoCareAsync(AutoCarePolicy policy, string today)
    {
        _autoCareRunActive = true;
        _log.Info("autocare-run-start");
        try
        {
            var ledger = _autoCareStore.LoadLedger();
            ledger.LastAutoRunDate = today;
            ledger.LastAutoRunAt = DateTimeOffset.Now;
            ledger.LastAutoRunConfirmed = 0;
            ledger.LastAutoRunStatus = "running";
            ledger.LastAutoRunDetail = "启动刷新完成，正在同一份内存快照上逐位处理。";
            _autoCareStore.SaveLedger(ledger);
            var snapshot = _snapshot;
            if (snapshot is null)
            {
                ledger.LastAutoRunStatus = "paused_precheck";
                ledger.LastAutoRunDetail = "启动刷新后没有可用快照，已暂停。";
                _autoCareStore.SaveLedger(ledger);
                return;
            }
            var targets = snapshot.Rows.Where(r => r.HasSpark).ToList();
            int sent = 0;
            int skipped = 0;
            var paused = false;
            string pauseStatus = "";
            string pauseDetail = "";

            foreach (var row in targets)
            {
                var policyNow = _autoCareStore.LoadOrCreatePolicy();
                if (!policyNow.IsEnabled)
                {
                    paused = true; pauseStatus = "stopped_by_user"; pauseDetail = "自动任务进行中用户关闭了总开关，剩余好友未处理。"; break;
                }
                var templates = policyNow.Templates.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                if (templates.Count == 0)
                {
                    paused = true; pauseStatus = "paused_failed"; pauseDetail = "没有已批准文案，自动任务已暂停。"; break;
                }
                ledger = _autoCareStore.LoadLedger();
                if (ledger.Entries.Any(e => e.Date == today && e.ConversationId == row.ConversationId && AutoCareActionStatus.OccupiesDailySlot(e.Status))) continue;
                var content = AutoCareStore.ChooseTemplate(templates, row.ConversationId);
                var entry = ledger.Entries.FirstOrDefault(e => e.Date == today && e.ConversationId == row.ConversationId);
                if (entry is null)
                {
                    entry = new AutoCareLedgerEntry { Date = today, ConversationId = row.ConversationId };
                    ledger.Entries.Add(entry);
                }
                entry.Status = AutoCareActionStatus.Sending;
                entry.Content = content;
                entry.Detail = "自动任务发送前占位，等待官方回执。";
                entry.ServerMessageId = null;
                entry.UpdatedAt = DateTimeOffset.Now;
                ledger.LastAutoRunStatus = "running";
                ledger.LastAutoRunDetail = $"正在处理：{row.DisplayName}";
                ledger.LastAutoRunConfirmed = sent;
                _autoCareStore.SaveLedger(ledger);
                RenewPage.UpdateContext(_snapshot, _isLoggedIn);
                DouyinSendSession? session = null;
                SendAttemptResult? result = null;
                try
                {
                    _log.Info("autocare-sending-one");
                    session = new DouyinSendSession(_paths, _log, row.DisplayName, content);
                    session.Show();
                    result = await session.Completion.WaitAsync(TimeSpan.FromSeconds(68));
                }
                catch (TimeoutException)
                {
                    try { session?.Close(); } catch { }
                    result = new SendAttemptResult { Uncertain = true, ClickDispatched = true, Error = "自动发送执行超时，结果不明，已占用当日名额。" };
                }
                catch (Exception ex)
                {
                    _log.Info($"autocare-send-exception type={ex.GetType().Name}");
                    result = new SendAttemptResult { Uncertain = true, ClickDispatched = true, Error = "自动发送执行异常，结果不明，已占用当日名额。" };
                }
                ledger = _autoCareStore.LoadLedger();
                entry = ledger.Entries.First(e => e.Date == today && e.ConversationId == row.ConversationId);
                entry.UpdatedAt = DateTimeOffset.Now;
                if (result.Confirmed)
                {
                    sent++;
                    entry.Status = AutoCareActionStatus.Confirmed;
                    entry.ServerMessageId = result.ServerMessageId;
                    entry.Detail = $"自动任务官方回执 HTTP {result.HttpResponseStatus}，业务 status_code={result.BusinessStatusCode}，编辑器已清空。";
                    ledger.LastAutoRunStatus = "running";
                    ledger.LastAutoRunConfirmed = sent;
                    ledger.LastAutoRunDetail = $"已自动确认发送 {sent} 位，继续处理下一位。";
                    _autoCareStore.SaveLedger(ledger);
                    _log.Info($"autocare-sent-confirmed total={sent}");
                    ShowToast($"自动续火花：已确认发送给 {row.DisplayName}（今日第 {sent} 位）。");
                    RenewPage.UpdateContext(_snapshot, _isLoggedIn);
                    await Task.Delay(3200);
                }
                else if (result.Uncertain)
                {
                    entry.Status = AutoCareActionStatus.Uncertain;
                    entry.Detail = result.Error ?? "自动发送结果不明，已占用当日名额。";
                    ledger.LastAutoRunStatus = "paused_uncertain";
                    ledger.LastAutoRunDetail = $"发送给 {row.DisplayName} 后结果不明，已立即暂停今日后续自动任务，禁止重发。";
                    _autoCareStore.SaveLedger(ledger);
                    paused = true; pauseStatus = "paused_uncertain"; pauseDetail = $"发送给 {row.DisplayName} 后结果不明，已立即暂停今日后续自动任务，禁止重发。";
                    break;
                }
                else
                {
                    if (!result.ClickDispatched)
                    {
                        // Validation failed before any typing or click. This
                        // recipient was not messaged; keep going in the same
                        // run without any intermediate network refresh.
                        skipped++;
                        entry.Status = AutoCareActionStatus.Skipped;
                        entry.Detail = result.Error ?? "发送前校验未通过，未输入文字也未点击发送。";
                        ledger.LastAutoRunStatus = "running";
                        ledger.LastAutoRunDetail = $"已跳过 {row.DisplayName}（未发送）：{entry.Detail}";
                        _autoCareStore.SaveLedger(ledger);
                        _log.Info($"autocare-skipped-before-send total={skipped}");
                        RenewPage.UpdateContext(_snapshot, _isLoggedIn);
                        continue;
                    }
                    entry.Status = AutoCareActionStatus.Failed;
                    entry.Detail = result.Error ?? "自动发送前中止，未占用名额。";
                    ledger.LastAutoRunStatus = "paused_failed";
                    ledger.LastAutoRunDetail = $"处理 {row.DisplayName} 失败，已立即暂停今日后续自动任务：{entry.Detail}";
                    _autoCareStore.SaveLedger(ledger);
                    paused = true; pauseStatus = "paused_failed"; pauseDetail = $"处理 {row.DisplayName} 失败，已立即暂停今日后续自动任务：{entry.Detail}";
                    break;
                }
            }
            ledger = _autoCareStore.LoadLedger();
            ledger.LastAutoRunConfirmed = sent;
            if (paused)
            {
                ledger.LastAutoRunStatus = pauseStatus;
                ledger.LastAutoRunDetail = pauseDetail;
            }
            else
            {
                ledger.LastAutoRunStatus = "completed";
                ledger.LastAutoRunDetail = sent > 0
                    ? $"今日自动任务完成，已确认发送 {sent} 位好友" + (skipped > 0 ? $"，另有 {skipped} 位未进入发送流程、未发送。" : "。")
                    : (skipped > 0 ? $"今日没有成功发送，已跳过 {skipped} 位未进入发送流程的好友。" : "今日没有待处理的好友，无需发送。");
            }
            _autoCareStore.SaveLedger(ledger);
            _log.Info($"autocare-run-end status={ledger.LastAutoRunStatus} confirmed={sent} skipped={skipped}");
            if (paused)
            {
                ShowToast($"自动续火花已暂停：{pauseDetail}");
            }
            else
            {
                ShowToast(ledger.LastAutoRunDetail);
            }

            // Exactly one post-run refresh. Its outcome is intentionally not
            // consulted for send decisions, ledger completion, or retries.
            _log.Info("autocare-postflight-start");
            var ignored = await RunBackgroundCaptureAsync();
            _log.Info($"autocare-postflight-ignored ok={ignored}");
        }
        catch (Exception ex)
        {
            _log.Info($"autocare-run-error type={ex.GetType().Name}");
            var ledger = _autoCareStore.LoadLedger();
            if (ledger.LastAutoRunDate == today)
            {
                ledger.LastAutoRunStatus = "paused_error";
                ledger.LastAutoRunDetail = "自动任务出现未预期异常，已暂停今日后续任务，请检查账本。";
                _autoCareStore.SaveLedger(ledger);
            }
            ShowToast("自动续火花出现异常，已暂停今日后续任务。");
        }
        finally
        {
            _autoCareRunActive = false;
            UpdateCadenceText();
            RenewPage.UpdateContext(_snapshot, _isLoggedIn);
        }
    }

    private async Task<bool> RunBackgroundCaptureAsync()
    {
        if (_captureInProgress || _manualSendInProgress || !_isLoggedIn) return false;
        _captureInProgress = true;
        UpdateCadenceText();
        _log.Info("background-sync-start");
        var succeeded = false;
        try
        {
            var session = new DouyinBrowserSession(_paths, _log, interactive: false);
            session.Show();
            var outcome = await session.Completion.WaitAsync(TimeSpan.FromSeconds(68));
            ApplyOutcome(outcome, interactive: false);
            succeeded = outcome.Success && outcome.Snapshot is not null;
        }
        catch (TimeoutException)
        {
            _log.Info("background-sync-timeout");
            MarkFailureAfterCapture("同步超时，请稍后重新启动程序重试。");
        }
        catch (Exception ex)
        {
            _log.Info($"background-sync-exception type={ex.GetType().Name}");
            MarkFailureAfterCapture("同步出现异常，请稍后重新启动程序重试。");
        }
        finally
        {
            _captureInProgress = false;
            UpdateCadenceText();
        }
        return succeeded;
    }

    private void ApplyOutcome(CaptureOutcome outcome, bool interactive)
    {
        if (outcome.Success && outcome.Snapshot is not null)
        {
            ApplyCaptureSuccess(outcome);
            return;
        }
        if (outcome.Cancelled)
        {
            if (interactive) ShowToast("已取消登录。");
            _log.Info("capture-cancelled");
            return;
        }
        if (outcome.SessionExpired)
        {
            _sessionExpired = true;
            MemberStatusText.Text = "登录已失效 · 点击重新登录";
            _log.Info("session-expired");
            ShowToast("登录状态已失效，请点击账号重新登录。");
            return;
        }
        _log.Info($"capture-failed interactive={interactive} error={outcome.Error}");
        MarkFailureAfterCapture(outcome.Error ?? "同步失败，请稍后重新启动程序重试。");
    }

    private void MarkFailureAfterCapture(string message)
    {
        ShowToast(message);
    }

    private void ApplyCaptureSuccess(CaptureOutcome outcome)
    {
        var snapshot = outcome.Snapshot!;
        MergeKnownNames(snapshot, _snapshot);
        _snapshot = snapshot;
        _store.SaveSnapshot(snapshot);
        _sessionExpired = false;

        if (outcome.Profile is not null)
        {
            _account = outcome.Profile;
        }
        else if (_account is null)
        {
            _account = new AccountProfile { Nickname = "抖音用户", SavedAt = DateTimeOffset.Now };
        }
        _store.SaveAccount(_account);
        ApplyAccountVisual(_account);
        if (!string.IsNullOrWhiteSpace(_account.AvatarUrl) && (!File.Exists(_paths.AvatarPath) || outcome.Profile is not null))
        {
            _ = DownloadAvatarAsync(_account);
        }
        else
        {
            LoadLocalAvatarIfPresent();
        }

        _isLoggedIn = true;
        SetAccountState(true);
        SparksPage.SetSnapshot(snapshot);
        RenewPage.UpdateContext(_snapshot, _isLoggedIn);
        _log.Info($"sync-success rows={snapshot.Rows.Count} sparks={snapshot.SparkCount}");
        ShowToast($"同步完成：{snapshot.Rows.Count} 条会话，{snapshot.SparkCount} 条火花状态。");
    }

    private static void MergeKnownNames(SparkSnapshot fresh, SparkSnapshot? previous)
    {
        if (previous is null) return;
        var known = previous.Rows
            .Where(r => !string.IsNullOrWhiteSpace(r.DisplayName) && !r.DisplayName.StartsWith("好友 ", StringComparison.Ordinal))
            .GroupBy(r => r.ConversationId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().DisplayName, StringComparer.Ordinal);
        foreach (var row in fresh.Rows)
        {
            if (known.TryGetValue(row.ConversationId, out var name))
            {
                row.DisplayName = name;
            }
        }
    }

    private void ApplyAccountVisual(AccountProfile account)
    {
        MemberNameText.Text = string.IsNullOrWhiteSpace(account.Nickname) ? "抖音用户" : account.Nickname;
        if (_sessionExpired)
        {
            MemberStatusText.Text = "登录已失效 · 点击重新登录";
        }
        else
        {
            MemberStatusText.Text = "已登录 · 抖音账号";
        }
        if (_sessionExpired || !File.Exists(_paths.AvatarPath))
        {
            MemberAvatarSurface.Background = Application.Current.FindResource("Brush.Brand") as Brush;
            MemberAvatarHighlight.Visibility = Visibility.Visible;
            MemberAvatarText.Visibility = Visibility.Visible;
            MemberAvatarText.Text = FirstTextElement(MemberNameText.Text);
        }
    }

    private void LoadLocalAvatarIfPresent()
    {
        if (!File.Exists(_paths.AvatarPath)) return;
        try
        {
            var bytes = File.ReadAllBytes(_paths.AvatarPath);
            if (bytes.Length == 0 || bytes.Length > 4 * 1024 * 1024) return;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 96;
            bitmap.StreamSource = new MemoryStream(bytes);
            bitmap.EndInit();
            bitmap.Freeze();
            var imageBrush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
            imageBrush.Freeze();
            MemberAvatarSurface.Background = imageBrush;
            MemberAvatarHighlight.Visibility = Visibility.Collapsed;
            MemberAvatarText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            _log.Info($"avatar-load-failed type={ex.GetType().Name}");
        }
    }

    private async Task DownloadAvatarAsync(AccountProfile account)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(account.AvatarUrl)) return;
            var bytes = await AvatarHttpClient.GetByteArrayAsync(account.AvatarUrl);
            if (bytes.Length == 0 || bytes.Length > 5 * 1024 * 1024) return;
            var temp = _paths.AvatarPath + ".download";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, _paths.AvatarPath, overwrite: true);
            _log.Info("avatar-downloaded");
            if (_account is not null) LoadLocalAvatarIfPresent();
        }
        catch (Exception ex)
        {
            _log.Info($"avatar-download-failed type={ex.GetType().Name}");
        }
    }

    private async void Logout_Click(object sender, RoutedEventArgs e)
    {
        if (_captureInProgress || _manualSendInProgress || _autoCareRunActive)
        {
            ShowToast("正在同步中，请稍后再退出登录。");
            return;
        }
        _sessionExpired = false;
        _isLoggedIn = false;
        _account = null;
        _snapshot = null;
        _store.ClearAccountData();
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                if (Directory.Exists(_paths.ProfileDirectory)) Directory.Delete(_paths.ProfileDirectory, recursive: true);
                break;
            }
            catch (IOException)
            {
                await Task.Delay(180);
            }
            catch (UnauthorizedAccessException)
            {
                await Task.Delay(180);
            }
        }
        try { Directory.CreateDirectory(_paths.ProfileDirectory); } catch { }
        SetAccountState(false);
        SparksPage.SetSnapshot(null);
        MemberAvatarSurface.Background = Application.Current.FindResource("Brush.Brand") as Brush;
        MemberAvatarHighlight.Visibility = Visibility.Visible;
        MemberAvatarText.Visibility = Visibility.Visible;
        UpdateCadenceText();
        _log.Info("logout-local-session-cleared");
        ShowToast("已退出登录，本地账号会话与状态快照已清除。");
    }

    private void UpdateCadenceText()
    {
        if (_captureInProgress)
        {
            SparksPage.SetSyncText(_isLoggedIn ? "正在同步火花状态…" : "正在登录并同步…");
            return;
        }
        if (!_isLoggedIn)
        {
            SparksPage.SetSyncText("启动时同步一次");
            return;
        }
        if (_sessionExpired)
        {
            SparksPage.SetSyncText("登录已失效 · 请重新登录");
            return;
        }
        if (_snapshot is null)
        {
            SparksPage.SetSyncText("等待启动同步");
            return;
        }
        SparksPage.SetSyncText($"本次已同步 · {_snapshot.CapturedAt.LocalDateTime:HH:mm}");
    }

    private static string FirstTextElement(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return "抖";
        return System.Globalization.StringInfo.GetNextTextElement(trimmed, 0);
    }

    // ---------------------------------------------------------------------
    // In-app feedback
    // ---------------------------------------------------------------------

    private void ShowToast(string message)
    {
        _toastTimer.Stop();
        ToastText.Text = message;
        Toast.Visibility = Visibility.Visible;
        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150));
        Toast.BeginAnimation(OpacityProperty, fadeIn);
        _toastTimer.Start();
    }

    private void ToastTimer_Tick(object? sender, EventArgs e)
    {
        _toastTimer.Stop();
        var fadeOut = new DoubleAnimation(Toast.Opacity, 0, TimeSpan.FromMilliseconds(220));
        fadeOut.Completed += (_, _) => Toast.Visibility = Visibility.Collapsed;
        Toast.BeginAnimation(OpacityProperty, fadeOut);
    }

    // ---------------------------------------------------------------------
    // Window chrome
    // ---------------------------------------------------------------------

    private void TitleDragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleFillWindow();
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed && !_isFilled)
        {
            try { DragMove(); }
            catch (InvalidOperationException) { }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleFillWindow();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleFillWindow()
    {
        if (!_isFilled)
        {
            _restoreBounds = new Rect(Left, Top, Width, Height);
            var area = SystemParameters.WorkArea;
            Left = area.Left;
            Top = area.Top;
            Width = area.Width;
            Height = area.Height;
            _isFilled = true;
            ShadowBackdrop.Visibility = Visibility.Collapsed;
            WindowContent.Margin = new Thickness(0);
            SidebarSurface.CornerRadius = new CornerRadius(0);
            MainSurface.CornerRadius = new CornerRadius(0);
            MaximizeButton.ToolTip = "还原";
        }
        else if (_restoreBounds.Width > 0 && _restoreBounds.Height > 0)
        {
            Left = _restoreBounds.Left;
            Top = _restoreBounds.Top;
            Width = _restoreBounds.Width;
            Height = _restoreBounds.Height;
            _isFilled = false;
            ShadowBackdrop.Visibility = Visibility.Visible;
            WindowContent.Margin = new Thickness(14);
            SidebarSurface.CornerRadius = new CornerRadius(26, 0, 0, 26);
            MainSurface.CornerRadius = new CornerRadius(0, 26, 26, 0);
            MaximizeButton.ToolTip = "最大化";
        }
    }
}
