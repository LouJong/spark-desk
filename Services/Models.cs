using System.Text.Json.Serialization;

namespace SparkDesk.Services;

public sealed class SparkRow
{
    public string ConversationId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string StatusText { get; set; } = "";
    public bool HasSpark { get; set; }
    public int State { get; set; }
    public string Level { get; set; } = "";
    public string SimplifiedText { get; set; } = "";
    public string Tone { get; set; } = "muted";
    public long? Days { get; set; }
    public long? RealDays { get; set; }
    public int? RecoverDays { get; set; }
    public int? RecoverNeedDays { get; set; }
    public int? RecoverDeadlineDays { get; set; }

    [JsonIgnore]
    public string IconKind => Tone == "heart" ? "heart" : "flame";
}

public sealed class SparkSnapshot
{
    public DateTimeOffset CapturedAt { get; set; }
    public DateTimeOffset ServerTime { get; set; }
    public List<SparkRow> Rows { get; set; } = new();

    [JsonIgnore]
    public int SparkCount => Rows.Count(r => r.HasSpark);
}

public sealed class AccountProfile
{
    public string Nickname { get; set; } = "抖音用户";
    public string? UserId { get; set; }
    public string? AvatarUrl { get; set; }
    public DateTimeOffset SavedAt { get; set; }
}

public sealed class CaptureOutcome
{
    public bool Success { get; set; }
    public bool Cancelled { get; set; }
    public bool SessionExpired { get; set; }
    public string? Error { get; set; }
    public SparkSnapshot? Snapshot { get; set; }
    public AccountProfile? Profile { get; set; }
}

public sealed class ManualSendRequest
{
    public string ConversationId { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Content { get; init; } = "";
}

public sealed class SendAttemptResult
{
    public bool Confirmed { get; set; }
    public bool Uncertain { get; set; }
    public bool Cancelled { get; set; }
    public string? Error { get; set; }
    public string? ServerMessageId { get; set; }
    public int BusinessStatusCode { get; set; } = -1;
    public int HttpResponseStatus { get; set; }
    public bool ClickDispatched { get; set; }
    public bool EditorCleared { get; set; }
    public bool MessageVisible { get; set; }
}
