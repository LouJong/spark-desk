using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace SparkDesk.Services;

internal enum ThemeChoice { Orange, Light, Dark, System }

internal sealed class ThemeManager
{
    public const string GlassResourceKey = "Appearance.LiquidGlass";
    private const string ThemeFile = "theme.txt";
    private const string GlassFile = "button-glass.txt";
    private readonly AppPaths _paths;
    private readonly ResourceDictionary _resources = Application.Current.Resources;
    private ResourceDictionary _palette;

    public ThemeChoice Choice { get; private set; }
    public ThemeChoice Effective { get; private set; } = ThemeChoice.Orange;
    public bool LiquidGlass => _resources[GlassResourceKey] is true;
    public event Action? PaletteChanged;

    public ThemeManager(AppPaths paths)
    {
        _paths = paths;
        _resources[GlassResourceKey] = ReadPreference(GlassFile) == "on";
        _palette = _resources.MergedDictionaries.Single(d => d.Contains("Brush.WindowBg"));
        var saved = ReadPreference(ThemeFile);
        if (Enum.TryParse<ThemeChoice>(saved, out var choice) && choice.ToString() == saved && Enum.IsDefined(choice))
            Choice = choice;
        Apply();
    }

    public bool Select(ThemeChoice choice)
    {
        Choice = choice;
        Apply();
        return WritePreference(ThemeFile, choice.ToString());
    }

    public bool SetLiquidGlass(bool enabled)
    {
        _resources[GlassResourceKey] = enabled;
        return WritePreference(GlassFile, enabled ? "on" : "off");
    }

    private string? ReadPreference(string fileName)
    {
        try
        {
            var path = Path.Combine(_paths.AppearanceDirectory, fileName);
            // Older versions kept both preferences alongside account data.
            if (!File.Exists(path)) path = Path.Combine(_paths.DataDirectory, fileName);
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool WritePreference(string fileName, string value)
    {
        try
        {
            var directory = Directory.CreateDirectory(_paths.AppearanceDirectory);
            var path = Path.Combine(directory.FullName, fileName);
            var temp = Path.Combine(directory.FullName, Path.GetRandomFileName());
            try
            {
                File.WriteAllText(temp, value);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void RefreshSystemTheme()
    {
        if (Choice == ThemeChoice.System) Apply();
    }

    private void Apply()
    {
        var next = Choice == ThemeChoice.System ? WindowsAppTheme() : Choice;
        if (Effective == next) return;
        var palette = new ResourceDictionary { Source = new Uri($"pack://application:,,,/SparkDesk;component/Themes/{next}.xaml") };
        var dictionaries = _resources.MergedDictionaries;
        dictionaries[dictionaries.IndexOf(_palette)] = palette;
        _palette = palette;
        Effective = next;
        PaletteChanged?.Invoke();
    }

    private static ThemeChoice WindowsAppTheme()
    {
        try
        {
            const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            return Registry.GetValue(key, "AppsUseLightTheme", 1) is 0 ? ThemeChoice.Dark : ThemeChoice.Light;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ThemeChoice.Light;
        }
    }

    public static Brush GetBrush(string name) => (Brush)Application.Current.FindResource("Brush." + name);
}
