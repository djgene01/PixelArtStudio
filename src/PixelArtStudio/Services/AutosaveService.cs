using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Services;

/// <summary>Where an autosave came from, stored next to it as <c>{session}.json</c>.</summary>
public sealed record AutosaveInfo(string? OriginalPath, string Name, DateTime SavedUtc, int Pid);

/// <summary>An autosave left behind by a session that did not close normally.</summary>
public sealed record RecoverableAutosave(string ProjectPath, string InfoPath, AutosaveInfo Info);

/// <summary>
/// Saves a copy of unsaved work every few minutes to %LocalAppData%\PixelArtStudio\autosave, so it can be recovered
/// after a crash. The copy is deleted after a normal save, when another document is opened, and on a clean exit.
/// </summary>
public sealed class AutosaveService
{
    /// <summary>Documents with more distinct cel memory than this autosave less often, because each autosave clones them.</summary>
    public const long LargeDocumentBytes = 512L << 20;

    public const int LargeDocumentMinutes = 10;

    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PixelArtStudio", "autosave");

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IAutosaveSource _source;
    private readonly DispatcherTimer _timer = new();
    private readonly string _projectPath;
    private readonly string _infoPath;
    private long _savedVersion = -1;
    private DateTime _lastSaveUtc = DateTime.UtcNow;
    private bool _saving;
    private bool _closed;

    public AutosaveService(IAutosaveSource source, AppSettings settings)
    {
        _source = source;
        Settings = settings;
        string session = Guid.NewGuid().ToString("N");
        _projectPath = Path.Combine(Folder, session + ProjectFile.Extension);
        _infoPath = Path.Combine(Folder, session + ".json");
        _timer.Interval = TimeSpan.FromSeconds(30);
        _timer.Tick += (_, _) => Tick();
        if (settings.AutosaveEnabled) _timer.Start();
    }

    public AppSettings Settings { get; }

    public bool Enabled
    {
        get => Settings.AutosaveEnabled;
        set
        {
            Settings.AutosaveEnabled = value;
            Settings.Save();
            if (value) _timer.Start();
            else
            {
                _timer.Stop();
                Discard();
            }
        }
    }

    /// <summary>Deletes this session's autosave, e.g. after the work was saved or replaced.</summary>
    public void Discard()
    {
        _savedVersion = _source.HistoryVersion;
        _lastSaveUtc = DateTime.UtcNow;
        TryDelete(_projectPath);
        TryDelete(_infoPath);
    }

    /// <summary>The sprite was closed: stops autosaving for good and deletes its recovery copy, even if one is being written.</summary>
    public void Close()
    {
        _closed = true;
        _timer.Stop();
        Discard();
    }

    private void Tick()
    {
        if (_saving || !_source.IsDirty || _source.HistoryVersion == _savedVersion || _source.IsBusyEditing) return;
        var doc = _source.Document;
        long bytes = doc.DistinctCels().Sum(c => (long)c.Pixels.Length * sizeof(uint));
        int minutes = bytes > LargeDocumentBytes ? Math.Max(Settings.AutosaveMinutes, LargeDocumentMinutes) : Settings.AutosaveMinutes;
        if (DateTime.UtcNow - _lastSaveUtc < TimeSpan.FromMinutes(minutes)) return;
        _ = SaveAsync(doc.Clone(), new AutosaveInfo(_source.FilePath, _source.DocumentName, DateTime.UtcNow, Environment.ProcessId),
            _source.HistoryVersion);
    }

    private async Task SaveAsync(SpriteDocument copy, AutosaveInfo info, long version)
    {
        _saving = true;
        _lastSaveUtc = DateTime.UtcNow;
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Folder);
                ProjectFile.Save(copy, _projectPath);
                SafeFile.WriteAllText(_infoPath, JsonSerializer.Serialize(info, JsonOptions));
            });
            if (_closed) Discard();
            else _savedVersion = version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _source.ReportAutosave($"Autosave failed: {ex.Message}");
        }
        finally
        {
            _saving = false;
        }
    }

    /// <summary>Autosaves from sessions that are no longer running (crashed or killed), newest first.</summary>
    public static List<RecoverableAutosave> FindRecoverable()
    {
        var found = new List<RecoverableAutosave>();
        if (!Directory.Exists(Folder)) return found;
        foreach (string infoPath in Directory.GetFiles(Folder, "*.json"))
        {
            string projectPath = Path.ChangeExtension(infoPath, ProjectFile.Extension);
            AutosaveInfo? info = null;
            try
            {
                info = JsonSerializer.Deserialize<AutosaveInfo>(File.ReadAllText(infoPath), JsonOptions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
            }
            if (info == null || !File.Exists(projectPath))
            {
                Delete(new RecoverableAutosave(projectPath, infoPath, new AutosaveInfo(null, "", default, 0)));
                continue;
            }
            if (info.Pid == Environment.ProcessId || IsRunningStudio(info.Pid)) continue;
            found.Add(new RecoverableAutosave(projectPath, infoPath, info));
        }
        return found.OrderByDescending(r => r.Info.SavedUtc).ToList();
    }

    public static void Delete(RecoverableAutosave autosave)
    {
        TryDelete(autosave.ProjectPath);
        TryDelete(autosave.InfoPath);
    }

    private static bool IsRunningStudio(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName.Equals(Process.GetCurrentProcess().ProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;   // no such process
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>What the autosave service needs from the editor.</summary>
public interface IAutosaveSource
{
    SpriteDocument Document { get; }
    string? FilePath { get; }
    string DocumentName { get; }
    bool IsDirty { get; }
    long HistoryVersion { get; }

    /// <summary>A stroke, floating selection or export is in progress, so the document should not be copied now.</summary>
    bool IsBusyEditing { get; }

    void ReportAutosave(string message);
}
