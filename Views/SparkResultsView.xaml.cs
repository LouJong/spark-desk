using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SparkDesk.Services;

namespace SparkDesk.Views;

public sealed class SparkRowDisplay
{
    public string DisplayName { get; init; } = "";
    public string AvatarText { get; init; } = "";
    public Brush AvatarBackground { get; init; } = Brushes.Transparent;
    public Brush AvatarForeground { get; init; } = Brushes.Black;
    public string StatusText { get; init; } = "";
    public string StatusDetail { get; init; } = "";
    public Brush StatusBackground { get; init; } = Brushes.Transparent;
    public Brush StatusBorder { get; init; } = Brushes.Transparent;
    public Brush StatusForeground { get; init; } = Brushes.Gray;
    public Brush IconFill { get; init; } = Brushes.Transparent;
    public Geometry? IconGeometry { get; init; }
    public Visibility IconVisibility { get; init; } = Visibility.Collapsed;
    public double StatusFontSize { get; init; } = 14.5;
    public FontWeight StatusFontWeight { get; init; } = FontWeights.Bold;
    public Thickness StatusTextMargin { get; init; } = new(6, 0, 0, 0);
}

public partial class SparkResultsView : UserControl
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

    public SparkResultsView()
    {
        InitializeComponent();
    }

    public void SetSnapshot(SparkSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            RowsItemsControl.ItemsSource = null;
            CountText.Text = "0";
            SyncSummaryText.Text = "还没有同步记录";
            return;
        }

        var rows = new List<SparkRowDisplay>(snapshot.Rows.Count);
        for (var i = 0; i < snapshot.Rows.Count; i++)
        {
            rows.Add(BuildRow(snapshot.Rows[i], i));
        }
        RowsItemsControl.ItemsSource = rows;
        CountText.Text = snapshot.Rows.Count.ToString(CultureInfo.InvariantCulture);
        var time = snapshot.CapturedAt.LocalDateTime;
        var timeText = time.Date == DateTime.Today
            ? time.ToString("HH:mm", CultureInfo.InvariantCulture)
            : time.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
        SyncSummaryText.Text = $"{snapshot.SparkCount} 条火花 · 最近同步 {timeText}";
    }

    private static SparkRowDisplay BuildRow(SparkRow row, int index)
    {
        var paletteIndex = Math.Abs(StableHash(row.ConversationId)) % AvatarBackgroundKeys.Length;
        var avatarBackground = Application.Current.FindResource(AvatarBackgroundKeys[paletteIndex]) as Brush ?? Brushes.Gainsboro;
        var avatarForeground = Application.Current.FindResource(AvatarForegroundKeys[paletteIndex]) as Brush ?? Brushes.DimGray;
        var avatarText = FirstTextElement(row.DisplayName);

        if (!row.HasSpark)
        {
            return new SparkRowDisplay
            {
                DisplayName = row.DisplayName,
                AvatarText = avatarText,
                AvatarBackground = avatarBackground,
                AvatarForeground = avatarForeground,
                StatusText = "暂无火花",
                StatusDetail = "该会话的连续聊天扩展数据不存在",
                StatusBackground = ThemeManager.GetBrush("Surface"),
                StatusBorder = ThemeManager.GetBrush("Line"),
                StatusForeground = ThemeManager.GetBrush("Ink4"),
                IconFill = Brushes.Transparent,
                IconGeometry = null,
                IconVisibility = Visibility.Collapsed,
                StatusFontSize = 11.5,
                StatusFontWeight = FontWeights.Medium,
                StatusTextMargin = new Thickness(0)
            };
        }

        if (row.Tone == "heart")
        {
            var foreground = ThemeManager.GetBrush("HeartText");
            return new SparkRowDisplay
            {
                DisplayName = row.DisplayName,
                AvatarText = avatarText,
                AvatarBackground = avatarBackground,
                AvatarForeground = avatarForeground,
                StatusText = row.StatusText,
                StatusDetail = $"state={row.State} · {row.Level}",
                StatusBackground = ThemeManager.GetBrush("HeartPill"),
                StatusBorder = ThemeManager.GetBrush("HeartLine"),
                StatusForeground = foreground,
                IconFill = foreground,
                IconGeometry = (Geometry)Application.Current.FindResource("Geo.Heart"),
                IconVisibility = Visibility.Visible,
                StatusFontSize = 14.5,
                StatusFontWeight = FontWeights.Bold,
                StatusTextMargin = new Thickness(6, 0, 0, 0)
            };
        }

        if (row.Tone == "flame")
        {
            var foreground = ThemeManager.GetBrush("FlameText");
            return new SparkRowDisplay
            {
                DisplayName = row.DisplayName,
                AvatarText = avatarText,
                AvatarBackground = avatarBackground,
                AvatarForeground = avatarForeground,
                StatusText = row.StatusText,
                StatusDetail = $"state={row.State} · {row.Level}",
                StatusBackground = ThemeManager.GetBrush("FlamePill"),
                StatusBorder = ThemeManager.GetBrush("FlameLine"),
                StatusForeground = foreground,
                IconFill = BrushFrom("#22FF7139"),
                IconGeometry = (Geometry)Application.Current.FindResource("Geo.Flame"),
                IconVisibility = Visibility.Visible,
                StatusFontSize = 14.5,
                StatusFontWeight = FontWeights.Bold,
                StatusTextMargin = new Thickness(6, 0, 0, 0)
            };
        }

        // Gray/normal, rekindling and other non-ordinary states are shown in a
        // muted tone, matching the raw "gray|..." level without inventing a label.
        var mutedForeground = ThemeManager.GetBrush("Ink3");
        var isText = !long.TryParse(row.StatusText, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        return new SparkRowDisplay
        {
            DisplayName = row.DisplayName,
            AvatarText = avatarText,
            AvatarBackground = avatarBackground,
            AvatarForeground = avatarForeground,
            StatusText = row.StatusText,
            StatusDetail = $"state={row.State} · {row.Level}" +
                          (row.Days.HasValue ? $" · {row.Days} 天" : ""),
            StatusBackground = ThemeManager.GetBrush("MutedPill"),
            StatusBorder = ThemeManager.GetBrush("Line"),
            StatusForeground = mutedForeground,
            IconFill = BrushFrom("#22978D85"),
            IconGeometry = (Geometry)Application.Current.FindResource("Geo.Flame"),
            IconVisibility = Visibility.Visible,
            StatusFontSize = isText ? 12.5 : 14.5,
            StatusFontWeight = isText ? FontWeights.SemiBold : FontWeights.Bold,
            StatusTextMargin = new Thickness(isText ? 5 : 6, 0, 0, 0)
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

    private static SolidColorBrush BrushFrom(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
