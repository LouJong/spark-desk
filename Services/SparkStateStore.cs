using System.IO;
using System.Text;
using System.Text.Json;

namespace SparkDesk.Services;

public sealed class SparkStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly AppPaths _paths;
    private readonly AppLog _log;

    public SparkStateStore(AppPaths paths, AppLog log)
    {
        _paths = paths;
        _log = log;
    }

    public AccountProfile? LoadAccount()
    {
        return Read<AccountProfile>(_paths.AccountPath);
    }

    public SparkSnapshot? LoadSnapshot()
    {
        var snapshot = Read<SparkSnapshot>(_paths.SnapshotPath);
        if (snapshot is null) return null;
        snapshot.Rows ??= new List<SparkRow>();
        return snapshot.Rows.Count == 0 ? null : snapshot;
    }

    public void SaveAccount(AccountProfile account)
    {
        Write(_paths.AccountPath, account);
    }

    public void SaveSnapshot(SparkSnapshot snapshot)
    {
        Write(_paths.SnapshotPath, snapshot);
    }

    public void ClearAccountData()
    {
        foreach (var path in new[] { _paths.AccountPath, _paths.SnapshotPath, _paths.AvatarPath })
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                _log.Info($"delete-state-failed type={ex.GetType().Name}");
            }
        }
    }

    private T? Read<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), JsonOptions);
        }
        catch (Exception ex)
        {
            _log.Info($"read-state-failed type={ex.GetType().Name} file={Path.GetFileName(path)}");
            return null;
        }
    }

    private void Write<T>(string path, T value)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, JsonOptions), new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }
}
