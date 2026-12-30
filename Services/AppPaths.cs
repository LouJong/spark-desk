using System.IO;
using System.Runtime.InteropServices;

namespace SparkDesk.Services;

/// <summary>
/// All runtime data lives under the current user's local application data.
/// The WebView2 profile is app-owned and separate from the user's Edge browser.
/// </summary>
public sealed class AppPaths
{
    public string Root { get; }
    public string DataDirectory { get; }
    public string AppearanceDirectory { get; }
    public string LogDirectory { get; }
    public string ProfileDirectory { get; }
    public string AccountPath { get; }
    public string SnapshotPath { get; }
    public string AvatarPath { get; }
    public string LogPath { get; }
    public string AutoCarePolicyPath { get; }
    public string AutoCareLedgerPath { get; }

    public AppPaths(string? overrideRoot = null)
    {
        var defaultRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SparkDesk");
        Root = Path.GetFullPath(overrideRoot ?? defaultRoot);
        DataDirectory = Path.Combine(Root, "data");
        AppearanceDirectory = overrideRoot is null ? DefaultAppearanceDirectory() : DataDirectory;
        LogDirectory = Path.Combine(Root, "logs");
        ProfileDirectory = Path.Combine(Root, "WebView2");
        AccountPath = Path.Combine(DataDirectory, "account.json");
        SnapshotPath = Path.Combine(DataDirectory, "snapshot.json");
        AvatarPath = Path.Combine(DataDirectory, "account-avatar.img");
        LogPath = Path.Combine(LogDirectory, "app.log");
        AutoCarePolicyPath = Path.Combine(DataDirectory, "autocare-policy.json");
        AutoCareLedgerPath = Path.Combine(DataDirectory, "autocare-ledger.json");
        EnsureBaseDirectories();
    }

    private string DefaultAppearanceDirectory()
    {
        // Low-integrity launches cannot write to LocalAppData. Only cosmetic
        // preferences belong in LocalLow, never account or automation data.
        var localAppDataLow = new Guid("A520A1A4-1780-4FF6-BD18-167343C5AF16");
        return SHGetKnownFolderPath(in localAppDataLow, 0, IntPtr.Zero, out var path) == 0
            ? Path.Combine(path, "SparkDesk", "appearance")
            : DataDirectory;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token,
        [MarshalAs(UnmanagedType.LPWStr)] out string path);

    public void EnsureBaseDirectories()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(ProfileDirectory);
    }
}
