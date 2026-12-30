using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SparkDesk.Services;

namespace SparkDesk.Views;

public sealed class AutoCareTemplateItem : INotifyPropertyChanged
{
    private string _text = "";

    public AutoCareTemplateItem(string text) => _text = text;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value ?? "";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class AutoCareRowDisplay
{
    public string DisplayName { get; init; } = "";
    public string AvatarText { get; init; } = "";
    public Brush AvatarBackground { get; init; } = Brushes.Gainsboro;
    public Brush AvatarForeground { get; init; } = Brushes.DimGray;
    public string CurrentSparkText { get; init; } = "";
    public string PlannedContent { get; init; } = "";
    public string PlanState { get; init; } = "";
    public string Detail { get; init; } = "";
    public Brush PlanStateBackground { get; init; } = Brushes.White;
    public Brush PlanStateBorder { get; init; } = Brushes.Gainsboro;
    public Brush PlanStateForeground { get; init; } = Brushes.DimGray;
}

public partial class RenewView : UserControl
{
    private static readonly string[] AvatarBackgroundKeys =
    {
        "Brush.AvatarPeach", "Brush.AvatarMint", "Brush.AvatarRose", "Brush.AvatarLilac",
        "Brush.AvatarLemon", "Brush.AvatarSky", "Brush.AvatarSage", "Brush.AvatarCocoa"
    };

    private static readonly string[] AvatarForegroundKeys =
    {
        "Avatar.InkPeach", "Avatar.InkMint", "Avatar.InkRose", "Avatar.InkLilac",
        "Avatar.InkLemon", "Avatar.InkSky", "Avatar.InkSage", "Avatar.InkCocoa"
    };

    private readonly ObservableCollection<AutoCareTemplateItem> _templateItems = new();
    private AutoCareStore? _store;
    private AutoCarePolicy? _policy;
    private AutoCareLedger _ledger = new();
    private AutoCarePreview? _lastPreview;
    private SparkSnapshot? _snapshot;
    private bool _loggedIn;
    private bool _initializing;
    private DispatcherTimer? _saveDebounce;

    public event Action<string>? Notify;
    public event Action? AutoCarePolicyChanged;
    public event Action<ManualSendRequest>? ManualSendRequested;

    public RenewView()
    {
        InitializeComponent();
        TemplatesItemsControl.ItemsSource = _templateItems;
    }

    public void Initialize(AppPaths paths, AppLog log)
    {
        _store = new AutoCareStore(paths, log);
        _policy = _store.LoadOrCreatePolicy();
        _ledger = _store.LoadLedger();
        _saveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _saveDebounce.Tick += (_, _) =>
        {
            _saveDebounce.Stop();
            PersistPolicyFromUi(includeTimes: false);
            RefreshPreview();
        };

        _initializing = true;
        MasterToggle.IsChecked = _policy.IsEnabled;
        foreach (var template in _policy.Templates)
        {
            AttachTemplate(new AutoCareTemplateItem(template));
        }
        _initializing = false;
        TemplateHintText.Text = "修改会自动保存；首条已预填为已批准的测试文案";
        RefreshPreview();
    }

    public void UpdateContext(SparkSnapshot? snapshot, bool loggedIn)
    {
        _snapshot = snapshot;
        _loggedIn = loggedIn;
        if (_store is not null && _policy is not null)
        {
            _ledger = _store.LoadLedger();
            RefreshPreview();
        }
    }

    private void AttachTemplate(AutoCareTemplateItem item)
    {
        item.PropertyChanged += (_, _) =>
        {
            if (_initializing) return;
            _saveDebounce?.Stop();
            _saveDebounce?.Start();
        };
        _templateItems.Add(item);
    }

    private void PersistPolicyFromUi(bool includeTimes)
    {
        if (_initializing || _store is null || _policy is null) return;
        _policy.Templates = _templateItems.Select(t => t.Text ?? "").Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        _policy.IsEnabled = MasterToggle.IsChecked == true;
        _store.SavePolicy(_policy);
    }

    internal void RefreshPreview()
    {
        if (_store is null || _policy is null) return;
        var preview = _store.BuildPreview(_policy, _ledger, _snapshot, _loggedIn);
        _lastPreview = preview;
        BannerTitle.Text = preview.Headline;
        BannerSubtitle.Text = preview.Subline;
        PlanCountText.Text = $"{preview.EligibleCount} 位";
        PlanSummaryText.Text = _snapshot is null
            ? "等待最新火花快照"
            : $"{preview.EligibleCount} 条火花状态 · 最近同步 {_snapshot.CapturedAt.LocalDateTime:HH:mm}";
        WindowStatusText.Text = $"开启即执行 · {(preview.IsEnabled ? "自动执行已启用" : "自动执行关闭")}";
        MasterStateText.Text = preview.IsEnabled ? "总开关已开启 · 自动执行已启用" : "总开关关闭 · 自动执行未启用";
        MasterStateText.SetResourceReference(ForegroundProperty, preview.IsEnabled ? "Brush.AccentStrong" : "Brush.WarmText");
        TemplateCountText.Text = $"{_policy.Templates.Count} 条";
        LedgerSummaryText.Text = $"今日 {preview.LedgerTotalToday} 条记录 · 已占用 {preview.LedgerLockedCount} 个名额";
        var ledgerLine = preview.LedgerTotalToday == 0
            ? "今日账本为空。发送前会先写入 sending 占位，只有已确认、发送中或结果不明的动作会占用名额，重启也不会重复。"
            : $"今日已有 {preview.LedgerLockedCount} 位好友占用名额，不会再次进入计划；结果以官方回执更新为 confirmed / failed / uncertain。";
        var today = DateTimeOffset.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (_ledger.LastAutoRunDate == today && !string.IsNullOrWhiteSpace(_ledger.LastAutoRunStatus))
        {
            var runText = _ledger.LastAutoRunStatus switch
            {
                "running" => "自动任务执行中",
                "completed" => "自动任务已完成",
                "stopped_by_user" => "已按你的操作停止",
                "interrupted" => "上次自动任务被中断，需人工核对",
                "paused_precheck" => "执行前刷新失败，已暂停",
                "paused_failed" => "自动任务失败，已暂停",
                "paused_uncertain" => "结果不明，已暂停且禁止自动重发",
                _ => "自动任务已暂停"
            };
            ledgerLine += $"\n自动状态：{runText}。{_ledger.LastAutoRunDetail}";
        }
        LedgerDetailText.Text = ledgerLine;
        var candidate = preview.Rows.FirstOrDefault(r =>
            _loggedIn && !string.IsNullOrWhiteSpace(r.PlannedContent) &&
            r.PlanState is not ("今日已处理" or "等待登录" or "缺少文案"));
        if (candidate is null)
        {
            ManualSendButton.IsEnabled = false;
            ManualSendInfoText.Text = !_loggedIn
                ? "登录并同步后，才能进行单好友手动确认发送。"
                : (!preview.HasTemplates ? "请先配置至少一条已批准文案。"
                    : "今天所有有火花好友都已在账本中占用名额，没有可手动测试的对象。");
        }
        else
        {
            ManualSendButton.IsEnabled = true;
            ManualSendInfoText.Text = $"下一位待确认对象：{candidate.DisplayName}。点击后会显示完整目标与原文，必须再次确认才会真实发送一次；{(preview.IsEnabled ? "自动执行已开启，仍可单独手动确认。" : "自动执行当前关闭，仅手动测试可用。")}";
        }

        var displayRows = new List<AutoCareRowDisplay>(preview.Rows.Count);
        for (var i = 0; i < preview.Rows.Count; i++)
        {
            var row = preview.Rows[i];
            var paletteIndex = Math.Abs(StableHash(row.ConversationId)) % AvatarBackgroundKeys.Length;
            var stateBrush = StateBrushes(row.PlanState);
            var planned = string.IsNullOrWhiteSpace(row.PlannedContent) ? "尚未配置已批准文案" : row.PlannedContent;
            displayRows.Add(new AutoCareRowDisplay
            {
                DisplayName = row.DisplayName,
                AvatarText = FirstTextElement(row.DisplayName),
                AvatarBackground = FindBrush(AvatarBackgroundKeys[paletteIndex], "#FFE6CF"),
                AvatarForeground = FindBrush(AvatarForegroundKeys[paletteIndex], "#A54F25"),
                CurrentSparkText = string.IsNullOrWhiteSpace(row.CurrentSparkText) ? "当前火花：—" : $"当前火花：{row.CurrentSparkText}",
                PlannedContent = planned,
                PlanState = row.PlanState,
                Detail = row.Detail,
                PlanStateBackground = stateBrush.Background,
                PlanStateBorder = stateBrush.Border,
                PlanStateForeground = stateBrush.Foreground
            });
        }
        PreviewItemsControl.ItemsSource = displayRows;
    }

    private void MasterToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing || _policy is null || _store is null) return;
        _policy.IsEnabled = MasterToggle.IsChecked == true;
        _store.SavePolicy(_policy);
        RefreshPreview();
        Notify?.Invoke(_policy.IsEnabled
            ? "自动续火花总开关已开启。程序立即检查并开始自动发送，每人每日最多一次。"
            : "自动续火花总开关已关闭，自动任务不会执行，仍可手动确认测试。");
        if (_policy.IsEnabled) AutoCarePolicyChanged?.Invoke();
    }

    private void TemplateText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_initializing) return;
        _saveDebounce?.Stop();
        _saveDebounce?.Start();
    }

    private void AddTemplate_Click(object sender, RoutedEventArgs e)
    {
        AddTemplateFromBox();
    }

    private void NewTemplateBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddTemplateFromBox();
            e.Handled = true;
        }
    }

    private void AddTemplateFromBox()
    {
        if (_policy is null || _store is null) return;
        var text = (NewTemplateBox.Text ?? "").Trim();
        if (text.Length == 0)
        {
            TemplateHintText.Text = "请输入一条非空文案，最多 200 字";
            TemplateHintText.SetResourceReference(ForegroundProperty, "Brush.Danger");
            return;
        }
        if (_templateItems.Any(t => string.Equals(t.Text?.Trim(), text, StringComparison.Ordinal)))
        {
            TemplateHintText.Text = "这条文案已经存在，不需要重复添加";
            TemplateHintText.SetResourceReference(ForegroundProperty, "Brush.Danger");
            return;
        }
        if (text.Length > 200) text = text[..200];
        AttachTemplate(new AutoCareTemplateItem(text));
        NewTemplateBox.Text = "";
        PersistPolicyFromUi(includeTimes: false);
        TemplateHintText.Text = $"已添加并保存，共 {_templateItems.Count} 条已批准文案";
        TemplateHintText.SetResourceReference(ForegroundProperty, "Brush.MutedText");
        RefreshPreview();
        Notify?.Invoke("已添加并保存一条自动续火花批准文案。");
    }

    private void RemoveTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (_policy is null || _store is null) return;
        if ((sender as Button)?.DataContext is not AutoCareTemplateItem item) return;
        _templateItems.Remove(item);
        PersistPolicyFromUi(includeTimes: false);
        TemplateHintText.Text = _templateItems.Count == 0
            ? "当前没有已批准文案，计划不会进入执行队列"
            : $"已删除，保留 {_templateItems.Count} 条已批准文案";
        TemplateHintText.SetResourceReference(ForegroundProperty, _templateItems.Count == 0 ? "Brush.Danger" : "Brush.MutedText");
        RefreshPreview();
    }

    private void ManualSend_Click(object sender, RoutedEventArgs e)
    {
        if (_lastPreview is null || _policy is null) return;
        var candidate = _lastPreview.Rows.FirstOrDefault(r =>
            _loggedIn && !string.IsNullOrWhiteSpace(r.PlannedContent) &&
            r.PlanState is not ("今日已处理" or "等待登录" or "缺少文案"));
        if (candidate is null)
        {
            Notify?.Invoke("当前没有可手动确认发送的好友。");
            return;
        }
        ManualSendRequested?.Invoke(new ManualSendRequest
        {
            ConversationId = candidate.ConversationId,
            DisplayName = candidate.DisplayName,
            Content = candidate.PlannedContent
        });
    }

    private sealed record StatePalette(Brush Background, Brush Border, Brush Foreground);

    private static StatePalette StateBrushes(string state)
    {
        return state switch
        {
            "待手动确认" => new StatePalette(ThemeManager.GetBrush("AccentSoft"), ThemeManager.GetBrush("AccentLine"), ThemeManager.GetBrush("AccentStrong")),
            "今日已处理" => new StatePalette(ThemeManager.GetBrush("SuccessSoft"), ThemeManager.GetBrush("SuccessLine"), ThemeManager.GetBrush("SuccessText")),
            "缺少文案" => new StatePalette(ThemeManager.GetBrush("HeartPill"), ThemeManager.GetBrush("HeartLine"), ThemeManager.GetBrush("Danger")),
            "窗口外" => new StatePalette(ThemeManager.GetBrush("WarningSoft"), ThemeManager.GetBrush("WarningLine"), ThemeManager.GetBrush("WarningText")),
            _ => new StatePalette(ThemeManager.GetBrush("Hover"), ThemeManager.GetBrush("Line"), ThemeManager.GetBrush("MutedText"))
        };
    }

    private static string FirstTextElement(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return "友";
        return StringInfo.GetNextTextElement(trimmed, 0);
    }

    private static int StableHash(string value)
    {
        unchecked
        {
            var hash = 17;
            foreach (var ch in value) hash = hash * 31 + ch;
            return hash;
        }
    }

    private static Brush FindBrush(string key, string fallback)
    {
        return Application.Current.TryFindResource(key) as Brush ?? BrushFrom(fallback);
    }

    private static SolidColorBrush BrushFrom(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
