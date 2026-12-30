using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SparkDesk.Services;

/// <summary>
/// Owns one isolated, app-owned WebView2 profile. It loads the official chat
/// page, lets the user complete the official login when interactive, and reads
/// structured IM data passively through the WebView2 DevTools Protocol.
/// The window is only a session host; the product UI lives in MainWindow.
/// </summary>
public sealed class DouyinBrowserSession : Window
{
    private const string TargetUrl = "https://www.douyin.com/chat?isPopup=1";
    private static readonly string[] AuthCookieNames = { "sessionid", "sessionid_ss", "sid_tt", "uid_tt", "uid_tt_ss", "passport_auth_status" };
    private static readonly string[] Events =
    {
        "Network.responseReceived", "Network.loadingFinished",
        "Network.webSocketCreated", "Network.webSocketClosed"
    };

    private readonly AppPaths _paths;
    private readonly AppLog _log;
    private readonly bool _interactive;
    private readonly WebView2 _view = new();
    private readonly List<CoreWebView2DevToolsProtocolEventReceiver> _receivers = new();
    private readonly HashSet<string> _targetRequestIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _profileRequestIds = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<(string Id, int Kind)> _bodyQueue = new();
    private readonly TaskCompletionSource<CaptureOutcome> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<byte[]> _targetBody = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<byte[]> _profileBody = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _lifetime = new();
    private Window? _ownerWindow;
    private CoreWebView2? _core;
    private volatile bool _closed;
    private volatile bool _stopPump;
    private bool _completed;

    public Task<CaptureOutcome> Completion => _completion.Task;

    public DouyinBrowserSession(AppPaths paths, AppLog log, bool interactive)
    {
        _paths = paths;
        _log = log;
        _interactive = interactive;
        Title = interactive ? "登录抖音账号 · 火花助手" : "火花助手同步会话";
        if (interactive)
        {
            var owner = Application.Current?.MainWindow;
            _ownerWindow = owner;
            if (owner is not null && !ReferenceEquals(owner, this))
            {
                Owner = owner;
                owner.LocationChanged += Owner_PositionChanged;
                owner.SizeChanged += Owner_PositionChanged;
            }
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = false;
            ShowInTaskbar = false;
            ShowActivated = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = 1000;
            Height = 760;
            Content = BuildIntegratedLoginSurface();
        }
        else
        {
            WindowStyle = WindowStyle.None;
            Width = 1100;
            Height = 760;
            Left = -32000;
            Top = -32000;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Content = _view;
        }
        SetResourceReference(BackgroundProperty, "Brush.Surface");
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private FrameworkElement BuildIntegratedLoginSurface()
    {
        var root = new Grid();
        root.SetResourceReference(Grid.BackgroundProperty, "Brush.Surface");
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(22, 13, 16, 13)
        };
        header.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceSoft");
        header.SetResourceReference(Border.BorderBrushProperty, "Brush.Line");
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch (InvalidOperationException) { }
            }
        };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var mark = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(11),
            Background = Application.Current?.TryFindResource("Brush.Brand") as Brush ?? Brushes.OrangeRed,
            Effect = Application.Current?.TryFindResource("Shadow.SmallWarm") as System.Windows.Media.Effects.Effect,
            VerticalAlignment = VerticalAlignment.Center
        };
        mark.Child = new System.Windows.Shapes.Path
        {
            Width = 19, Height = 19, Stretch = Stretch.Uniform,
            Data = Application.Current?.TryFindResource("Geo.Flame") as Geometry,
            Stroke = Brushes.White, StrokeThickness = 1.9,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, Fill = new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255))
        };
        Grid.SetColumn(mark, 0);
        headerGrid.Children.Add(mark);

        var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        var title = new TextBlock { Text = "登录抖音账号", FontSize = 16, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Ink");
        copy.Children.Add(title);
        var subtitle = new TextBlock
        {
            Text = "使用抖音 App 完成官方扫码，登录后自动同步火花状态", FontSize = 11.5,
            Margin = new Thickness(0, 3, 0, 0)
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "Brush.MutedText");
        copy.Children.Add(subtitle);
        Grid.SetColumn(copy, 1);
        headerGrid.Children.Add(copy);

        var close = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, ToolTip = "取消登录",
            Child = new TextBlock
            {
                Text = "✕", FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        close.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        ((TextBlock)close.Child).SetResourceReference(TextBlock.ForegroundProperty, "Brush.Ink3");
        close.MouseLeftButtonUp += (_, _) => Close();
        Grid.SetColumn(close, 2);
        headerGrid.Children.Add(close);
        header.Child = headerGrid;
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        Grid.SetRow(_view, 1);
        root.Children.Add(_view);
        return root;
    }

    private void Owner_PositionChanged(object? sender, EventArgs e)
    {
        if (!_interactive || _ownerWindow is null) return;
        var owner = _ownerWindow;
        if (owner.WindowState == WindowState.Minimized) return;
        var width = Math.Min(1000, Math.Max(760, owner.Width - 350));
        var height = Math.Min(760, Math.Max(600, owner.Height - 100));
        var areaLeft = owner.Left + 300;
        var areaWidth = owner.Width - 314;
        Left = areaLeft + Math.Max(0, (areaWidth - width) / 2);
        Top = owner.Top + Math.Max(0, (owner.Height - height) / 2);
        Width = width;
        Height = height;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_interactive) Owner_PositionChanged(null, EventArgs.Empty);
            _paths.EnsureBaseDirectories();
            _log.Info($"browser-session-start mode={(_interactive ? "interactive" : "background")}");
            // Keep this empty in production: verbose Chromium logging attached a
            // visible console window to the WebView2 child process.
            var options = new CoreWebView2EnvironmentOptions();
            _log.Info("browser-environment-creating");
            var environment = await CoreWebView2Environment.CreateAsync(null, _paths.ProfileDirectory, options);
            _log.Info("browser-environment-created");
            if (_closed) return;
            await _view.EnsureCoreWebView2Async(environment);
            _log.Info("browser-controller-created");
            if (_closed) return;
            var core = _view.CoreWebView2;
            _core = core;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = _interactive;
            core.Settings.IsBuiltInErrorPageEnabled = true;

            core.NavigationCompleted += (_, args) => _log.Info($"browser-navigation success={args.IsSuccess}");
            core.ProcessFailed += (_, args) => _log.Info($"browser-process-failed kind={args.ProcessFailedKind}");
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                {
                    core.Navigate(uri.AbsoluteUri);
                }
            };
            core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, args) => args.Cancel = true;

            foreach (var name in Events)
            {
                var receiver = core.GetDevToolsProtocolEventReceiver(name);
                receiver.DevToolsProtocolEventReceived += (_, args) => OnCdpEvent(name, args.ParameterObjectAsJson);
                _receivers.Add(receiver);
            }
            _log.Info("browser-events-hooked");
            var enableResult = await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
            _log.Info($"browser-network-enabled result={enableResult}");
            if (_closed) return;
            _log.Info("browser-navigate-started");
            core.Navigate(TargetUrl);
            _ = BodyPumpAsync(core);
            await CoordinateAsync(core);
        }
        catch (Exception ex)
        {
            _log.Info($"browser-session-fatal type={ex.GetType().Name}");
            Complete(new CaptureOutcome { Success = false, Error = "无法启动应用内登录会话，请稍后重试。" });
            CloseQuietly();
        }
    }

    private void OnCdpEvent(string name, string json)
    {
        if (_closed || _completed) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (name == "Network.responseReceived")
            {
                var id = root.TryGetProperty("requestId", out var idEl) ? idEl.GetString() : null;
                if (string.IsNullOrEmpty(id)) return;
                if (!root.TryGetProperty("response", out var response)) return;
                var url = response.TryGetProperty("url", out var urlEl) ? urlEl.GetString() : null;
                var status = response.TryGetProperty("status", out var statusEl) ? statusEl.GetInt32() : 0;
                if (status != 200 || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
                if (uri.Host == "imapi.douyin.com" && uri.AbsolutePath == "/v1/message/get_message_by_init")
                {
                    lock (_targetRequestIds) _targetRequestIds.Add(id);
                    _log.Info("network-target-response-seen");
                }
                else if (uri.Host.EndsWith("douyin.com", StringComparison.OrdinalIgnoreCase) &&
                         uri.AbsolutePath.TrimEnd('/').EndsWith("/aweme/v1/web/user/profile/self", StringComparison.OrdinalIgnoreCase))
                {
                    lock (_profileRequestIds) _profileRequestIds.Add(id);
                }
            }
            else if (name == "Network.loadingFinished")
            {
                var id = root.TryGetProperty("requestId", out var idEl) ? idEl.GetString() : null;
                if (string.IsNullOrEmpty(id)) return;
                int kind = 0;
                lock (_targetRequestIds)
                {
                    if (_targetRequestIds.Contains(id)) kind = 1;
                    else lock (_profileRequestIds)
                    {
                        if (_profileRequestIds.Contains(id)) kind = 2;
                    }
                }
                if (kind != 0) _bodyQueue.Enqueue((id, kind));
            }
            else if (name == "Network.webSocketCreated")
            {
                var host = "";
                if (root.TryGetProperty("url", out var wsUrl) && Uri.TryCreate(wsUrl.GetString(), UriKind.Absolute, out var parsed)) host = parsed.Host;
                if (host.Contains("im", StringComparison.OrdinalIgnoreCase)) _log.Info("network-im-websocket-created");
            }
        }
        catch (Exception ex)
        {
            _log.Info($"cdp-event-error type={ex.GetType().Name}");
        }
    }

    private async Task BodyPumpAsync(CoreWebView2 core)
    {
        while (!_stopPump)
        {
            if (!_bodyQueue.TryDequeue(out var item))
            {
                await Task.Delay(100);
                continue;
            }
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var param = JsonSerializer.Serialize(new { requestId = item.Id });
                    var raw = await core.CallDevToolsProtocolMethodAsync("Network.getResponseBody", param);
                    using var doc = JsonDocument.Parse(raw);
                    var body = doc.RootElement.GetProperty("body").GetString() ?? "";
                    var isBase64 = doc.RootElement.TryGetProperty("base64Encoded", out var b) && b.GetBoolean();
                    var bytes = isBase64 ? Convert.FromBase64String(body) : Encoding.UTF8.GetBytes(body);
                    if (item.Kind == 1)
                    {
                        _log.Info($"network-target-body bytes={bytes.Length}");
                        _targetBody.TrySetResult(bytes);
                    }
                    else
                    {
                        _log.Info($"network-profile-body bytes={bytes.Length}");
                        _profileBody.TrySetResult(bytes);
                    }
                    break;
                }
                catch (Exception ex)
                {
                    if (attempt == 2) _log.Info($"network-body-read-failed kind={item.Kind} type={ex.GetType().Name}");
                    else await Task.Delay(180);
                }
            }
        }
    }

    private async Task CoordinateAsync(CoreWebView2 core)
    {
        var started = DateTime.UtcNow;
        while (!_closed)
        {
            try
            {
                var cookies = await core.CookieManager.GetCookiesAsync(TargetUrl);
                var auth = cookies.Any(c => AuthCookieNames.Contains(c.Name, StringComparer.OrdinalIgnoreCase));
                if (auth)
                {
                    _log.Info($"session-auth-detected mode={(_interactive ? "interactive" : "background")}");
                    Title = "登录成功 · 正在同步火花状态…";
                    break;
                }
            }
            catch (Exception ex) when (!_closed)
            {
                _log.Info($"auth-check-error type={ex.GetType().Name}");
            }
            if (!_interactive && (DateTime.UtcNow - started).TotalSeconds > 13)
            {
                Complete(new CaptureOutcome { Success = false, SessionExpired = true, Error = "登录状态已失效，请重新登录。" });
                CloseQuietly();
                return;
            }
            await Task.Delay(500);
        }
        if (_closed) return;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(42));
            var targetBytes = await _targetBody.Task.WaitAsync(timeout.Token);
            var snapshot = SparkProtobufParser.Parse(targetBytes);
            _log.Info($"protobuf-parsed rows={snapshot.Rows.Count} sparks={snapshot.SparkCount}");

            AccountProfile? profile = null;
            if (_profileBody.Task.IsCompleted || await Task.WhenAny(_profileBody.Task, Task.Delay(1800, timeout.Token)) == _profileBody.Task)
            {
                if (_profileBody.Task.IsCompletedSuccessfully)
                {
                    profile = SparkProtobufParser.ParseProfile(await _profileBody.Task);
                }
            }
            _log.Info($"account-profile-resolved={profile is not null}");

            try
            {
                var names = await ReadRenderedNamesAsync(core, timeout.Token);
                _log.Info($"display-name-labels={names.Count}");
                ApplyNames(snapshot, names);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !_closed)
            {
                _log.Info($"display-name-read-failed type={ex.GetType().Name}");
                ApplyNames(snapshot, Array.Empty<DisplayLabel>());
            }

            Complete(new CaptureOutcome
            {
                Success = true,
                Snapshot = snapshot,
                Profile = profile
            });
            await Task.Delay(120);
            CloseQuietly();
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
            {
                Complete(new CaptureOutcome { Success = false, Error = "等待火花数据超时，请稍后重试。" });
                CloseQuietly();
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or FormatException)
        {
            _log.Info($"protobuf-parse-failed type={ex.GetType().Name}");
            Complete(new CaptureOutcome { Success = false, Error = "火花数据结构与当前版本不匹配，本次同步未更新。" });
            CloseQuietly();
        }
        catch (Exception ex)
        {
            _log.Info($"capture-coordinate-failed type={ex.GetType().Name}");
            Complete(new CaptureOutcome { Success = false, Error = "读取火花状态时出现问题，请稍后重试。" });
            CloseQuietly();
        }
    }

    private sealed record DisplayLabel(string Name, string AvatarKey);

    private static void ApplyNames(SparkSnapshot snapshot, IReadOnlyList<DisplayLabel> labels)
    {
        for (var i = 0; i < snapshot.Rows.Count; i++)
        {
            var row = snapshot.Rows[i];
            if (string.IsNullOrWhiteSpace(row.DisplayName) && i < labels.Count && !string.IsNullOrWhiteSpace(labels[i].Name))
            {
                row.DisplayName = labels[i].Name;
            }
            if (string.IsNullOrWhiteSpace(row.DisplayName))
            {
                row.DisplayName = $"好友 {i + 1:00}";
            }
        }
    }

    private async Task<List<DisplayLabel>> ReadRenderedNamesAsync(CoreWebView2 core, CancellationToken token)
    {
        // Only display labels are read from rendered DOM. Spark state and numeric
        // values always come from the protobuf response, never from these nodes.
        var waitUntil = DateTime.UtcNow.AddSeconds(9);
        while (DateTime.UtcNow < waitUntil)
        {
            token.ThrowIfCancellationRequested();
            var countRaw = await core.ExecuteScriptAsync("document.querySelectorAll('[data-e2e=\"conversation-item\"]').length");
            if (int.TryParse(countRaw, out var count) && count > 0) break;
            await Task.Delay(250, token);
        }
        await Task.Delay(500, token);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<DisplayLabel>();
        var fractions = new[] { 0.0, 0.25, 0.5, 0.75, 1.0, 1.0 };
        foreach (var fraction in fractions)
        {
            var f = fraction.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            await core.ExecuteScriptAsync($$"""
                (() => {
                  const list = document.querySelector('.conversationConversationListwrapper');
                  if (!list) return;
                  const max = Math.max(0, list.scrollHeight - list.clientHeight);
                  list.scrollTop = Math.round(max * {{f}});
                  list.dispatchEvent(new Event('scroll', { bubbles: true }));
                })()
                """);
            await Task.Delay(fraction >= 1 ? 750 : 550, token);
            var raw = await core.ExecuteScriptAsync("""
                (() => {
                  const clean = s => String(s || '').replace(/\u00a0/g, ' ').replace(/\s+/g, ' ').trim();
                  const rows = Array.from(document.querySelectorAll('[data-e2e="conversation-item"]'));
                  return JSON.stringify(rows.map(row => {
                    const title = row.querySelector('.conversationConversationItemtitle');
                    const avatar = row.querySelector('img:not(.commonStreakicon)');
                    let avatarKey = '';
                    if (avatar && avatar.src) { try { avatarKey = new URL(avatar.src).pathname.split('/').pop() || ''; } catch (_) {} }
                    return { name: clean(title ? title.textContent : ''), avatarKey };
                  }));
                })()
                """);
            var inner = JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrEmpty(inner)) continue;
            var labels = JsonSerializer.Deserialize<List<DisplayLabel>>(inner, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
            foreach (var label in labels)
            {
                if (string.IsNullOrWhiteSpace(label.Name)) continue;
                var key = label.Name + "|" + label.AvatarKey;
                if (seen.Add(key)) result.Add(label);
            }
        }
        return result;
    }

    private void Complete(CaptureOutcome outcome)
    {
        _completed = true;
        _completion.TrySetResult(outcome);
    }

    private void CloseQuietly()
    {
        if (_closed) return;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_closed) Close();
            }));
        }
        catch
        {
            // Window may already be closing.
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _stopPump = true;
        if (_ownerWindow is not null)
        {
            _ownerWindow.LocationChanged -= Owner_PositionChanged;
            _ownerWindow.SizeChanged -= Owner_PositionChanged;
        }
        try { _lifetime.Cancel(); } catch { }
        if (!_completed)
        {
            _completed = true;
            _completion.TrySetResult(new CaptureOutcome { Success = false, Cancelled = true, Error = "已取消登录。" });
        }
        try { _view.Dispose(); } catch { }
        _lifetime.Dispose();
    }
}
