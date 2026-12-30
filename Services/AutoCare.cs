using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SparkDesk.Services;

public sealed class AutoCarePolicy
{
    public bool IsEnabled { get; set; }
    public string StartTime { get; set; } = "08:00";
    public string EndTime { get; set; } = "22:00";
    public List<string> Templates { get; set; } = new();
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class AutoCareActionStatus
{
    public const string Pending = "pending";
    public const string Prechecking = "prechecking";
    public const string Skipped = "skipped";
    public const string Sending = "sending";
    public const string SentUnverified = "sent_unverified";
    public const string Confirmed = "confirmed";
    public const string RetryWait = "retry_wait";
    public const string Failed = "failed";
    public const string Uncertain = "uncertain";

    public static bool OccupiesDailySlot(string status)
    {
        return status is Sending or SentUnverified or Confirmed or Uncertain;
    }
}

public sealed class AutoCareLedgerEntry
{
    public string Date { get; set; } = "";
    public string ConversationId { get; set; } = "";
    public string Status { get; set; } = AutoCareActionStatus.Pending;
    public string Content { get; set; } = "";
    public string? Detail { get; set; }
    public string? ServerMessageId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class AutoCareLedger
{
    public List<AutoCareLedgerEntry> Entries { get; set; } = new();
    public string LastAutoRunDate { get; set; } = "";
    public string LastAutoRunStatus { get; set; } = "";
    public string LastAutoRunDetail { get; set; } = "";
    public DateTimeOffset? LastAutoRunAt { get; set; }
    public int LastAutoRunConfirmed { get; set; }
}

public sealed class AutoCarePreviewRow
{
    public string ConversationId { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string CurrentSparkText { get; init; } = "";
    public string PlannedContent { get; init; } = "";
    public string PlanState { get; init; } = "";
    public string Detail { get; init; } = "";
}

public sealed class AutoCarePreview
{
    public bool LoggedIn { get; init; }
    public bool IsEnabled { get; init; }
    public bool HasTemplates { get; init; }
    public bool WithinWindow { get; init; }
    public string WindowText { get; init; } = "";
    public int EligibleCount { get; init; }
    public int LedgerLockedCount { get; init; }
    public int LedgerTotalToday { get; init; }
    public string Headline { get; init; } = "";
    public string Subline { get; init; } = "";
    public List<AutoCarePreviewRow> Rows { get; init; } = new();
}

/// <summary>
/// A1 persistence and read-only planning for auto-care. This class has no
/// sending capability by design; the future executor must be a separate
/// component gated by the same policy and daily ledger.
/// </summary>
public sealed class AutoCareStore
{
    public const string DefaultTestTemplate = "这是一条测试消息，大家不用理会喵";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly AppPaths _paths;
    private readonly AppLog _log;

    public AutoCareStore(AppPaths paths, AppLog log)
    {
        _paths = paths;
        _log = log;
    }

    public AutoCarePolicy LoadOrCreatePolicy()
    {
        try
        {
            if (File.Exists(_paths.AutoCarePolicyPath))
            {
                var policy = JsonSerializer.Deserialize<AutoCarePolicy>(File.ReadAllText(_paths.AutoCarePolicyPath, Encoding.UTF8), JsonOptions);
                if (policy is not null)
                {
                    policy.Templates ??= new List<string>();
                    if (!TimeOnly.TryParseExact(policy.StartTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) policy.StartTime = "08:00";
                    if (!TimeOnly.TryParseExact(policy.EndTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) policy.EndTime = "22:00";
                    return policy;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Info($"autocare-policy-read-failed type={ex.GetType().Name}");
        }

        var fresh = new AutoCarePolicy
        {
            IsEnabled = false,
            StartTime = "08:00",
            EndTime = "22:00",
            Templates = new List<string> { DefaultTestTemplate },
            UpdatedAt = DateTimeOffset.Now
        };
        SavePolicy(fresh);
        _log.Info("autocare-policy-created default-off");
        return fresh;
    }

    public void SavePolicy(AutoCarePolicy policy)
    {
        policy.Templates = policy.Templates
            .Select(t => (t ?? "").Trim())
            .Where(t => t.Length > 0)
            .Select(t => t.Length > 200 ? t[..200] : t)
            .ToList();
        policy.UpdatedAt = DateTimeOffset.Now;
        WriteAtomic(_paths.AutoCarePolicyPath, policy);
    }

    public AutoCareLedger LoadLedger()
    {
        try
        {
            if (File.Exists(_paths.AutoCareLedgerPath))
            {
                var ledger = JsonSerializer.Deserialize<AutoCareLedger>(File.ReadAllText(_paths.AutoCareLedgerPath, Encoding.UTF8), JsonOptions);
                if (ledger is not null)
                {
                    ledger.Entries ??= new List<AutoCareLedgerEntry>();
                    return ledger;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Info($"autocare-ledger-read-failed type={ex.GetType().Name}");
        }
        return new AutoCareLedger();
    }

    public void SaveLedger(AutoCareLedger ledger)
    {
        WriteAtomic(_paths.AutoCareLedgerPath, ledger);
    }

    public AutoCarePreview BuildPreview(AutoCarePolicy policy, AutoCareLedger ledger, SparkSnapshot? snapshot, bool loggedIn, DateTimeOffset? nowOverride = null)
    {
        var now = nowOverride ?? DateTimeOffset.Now;
        var today = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var templates = policy.Templates.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        var todayEntries = ledger.Entries.Where(e => e.Date == today).ToList();
        var lockedIds = todayEntries
            .Where(e => AutoCareActionStatus.OccupiesDailySlot(e.Status))
            .Select(e => e.ConversationId)
            .ToHashSet(StringComparer.Ordinal);
        var eligible = snapshot?.Rows.Where(r => r.HasSpark).ToList() ?? new List<SparkRow>();
        var rows = new List<AutoCarePreviewRow>();
        var lockedCount = 0;
        for (var i = 0; i < eligible.Count; i++)
        {
            var row = eligible[i];
            var planned = ChooseTemplate(templates, row.ConversationId);
            var isLocked = lockedIds.Contains(row.ConversationId);
            if (isLocked) lockedCount++;
            string state;
            string detail;
            if (!loggedIn)
            {
                state = "等待登录";
                detail = "登录并同步后生成计划";
            }
            else if (isLocked)
            {
                state = "今日已处理";
                detail = "账本已占用今日名额，不会重复发送";
            }
            else if (!policy.IsEnabled)
            {
                state = "仅预览";
                detail = "总开关关闭，不进入自动队列；可手动确认测试";
            }
            else if (templates.Count == 0)
            {
                state = "缺少文案";
                detail = "请先配置至少一条已批准文案";
            }
            else
            {
                state = "自动待执行";
                detail = "已开启自动执行；程序启动或开启开关后立即检查，今日未处理者逐位发送";
            }
            rows.Add(new AutoCarePreviewRow
            {
                ConversationId = row.ConversationId,
                DisplayName = row.DisplayName,
                CurrentSparkText = row.StatusText,
                PlannedContent = planned,
                PlanState = state,
                Detail = detail
            });
        }

        string headline;
        string subline;
        if (!loggedIn)
        {
            headline = "等待登录";
            subline = "登录并同步后会自动覆盖所有有火花的好友";
        }
        else if (eligible.Count == 0)
        {
            headline = "当前没有有火花的好友";
            subline = "等待下一次网络同步更新覆盖范围";
        }
        else if (!policy.IsEnabled)
        {
            headline = $"已预览 {eligible.Count} 位有火花好友";
            subline = "总开关关闭 · 自动计划不执行，仍可手动确认发送";
        }
        else if (templates.Count == 0)
        {
            headline = $"已覆盖 {eligible.Count} 位有火花好友";
            subline = "尚未配置已批准文案 · 不会发送";
        }
        else
        {
            headline = $"自动续火花已开启 · 覆盖 {eligible.Count} 位有火花好友";
            subline = "打开程序后立即检查 · 每人每日最多一次 · 异常自动暂停";
        }

        return new AutoCarePreview
        {
            LoggedIn = loggedIn,
            IsEnabled = policy.IsEnabled,
            HasTemplates = templates.Count > 0,
            WithinWindow = true,
            WindowText = "开启即执行",
            EligibleCount = eligible.Count,
            LedgerLockedCount = lockedCount,
            LedgerTotalToday = todayEntries.Count,
            Headline = headline,
            Subline = subline,
            Rows = rows
        };
    }

    private void WriteAtomic<T>(string path, T value)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, JsonOptions), new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    public static bool IsWithinWindow(AutoCarePolicy policy, DateTimeOffset now)
    {
        if (!TimeOnly.TryParseExact(policy.StartTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !TimeOnly.TryParseExact(policy.EndTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
        {
            return false;
        }
        var t = TimeOnly.FromDateTime(now.LocalDateTime);
        return start <= end ? t >= start && t < end : t >= start || t < end;
    }

    public static string ChooseTemplate(IReadOnlyList<string> templates, string conversationId)
    {
        if (templates.Count == 0) return "";
        return templates[StableIndex(conversationId, templates.Count)];
    }

    private static int StableIndex(string value, int count)
    {
        if (count <= 1) return 0;
        unchecked
        {
            uint hash = 2166136261;
            foreach (var ch in value) { hash ^= ch; hash *= 16777619; }
            return (int)(hash % (uint)count);
        }
    }
}
