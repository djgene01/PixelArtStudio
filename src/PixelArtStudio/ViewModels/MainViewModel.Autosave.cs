using System.IO;
using System.Windows;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Services;

namespace PixelArtStudio.ViewModels;

/// <summary>Autosave and crash recovery.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Save a recovery copy of unsaved work every few minutes (View menu).</summary>
    public bool AutosaveEnabled
    {
        get => _autosave?.Enabled ?? false;
        set
        {
            if (_autosave == null) return;
            _autosave.Enabled = value;
            OnPropertyChanged();
            StatusMessage = value
                ? $"Autosave is on: unsaved work is copied every {_autosave.Settings.AutosaveMinutes} minutes for recovery after a crash."
                : "Autosave is off.";
        }
    }

    long IAutosaveSource.HistoryVersion => History.Version;

    bool IAutosaveSource.IsBusyEditing => IsBusy || _strokeTool != null || _floating != null || _recorder != null;

    void IAutosaveSource.ReportAutosave(string message) => StatusMessage = message;

    /// <summary>Deletes this session's recovery copy; called on a clean exit.</summary>
    public void DiscardAutosave() => _autosave?.Discard();

    /// <summary>
    /// Offers to recover autosaves left by sessions that did not close normally. Recovers at most one (the editor
    /// holds one document); declined ones are deleted, the rest are offered at the next start. Returns true when a
    /// document was recovered.
    /// </summary>
    public bool OfferRecovery()
    {
        foreach (var item in AutosaveService.FindRecoverable())
        {
            string when = item.Info.SavedUtc.ToLocalTime().ToString("g");
            if (_dialogs.Ask($"Recover unsaved work on {item.Info.Name} from {when}?", "PixelArtStudio", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            {
                AutosaveService.Delete(item);
                continue;
            }
            try
            {
                var doc = ProjectFile.Load(item.ProjectPath);
                LoadDocument(doc, item.Info.OriginalPath, item.Info.Name);
                History.MarkUnsaved();
                StatusMessage = $"Recovered {item.Info.Name} from {when}. Save it to keep it.";
                AutosaveService.Delete(item);
                return true;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _dialogs.ShowError($"The recovery copy of {item.Info.Name} could not be read, so it was deleted.\n\n{ex.Message}");
                AutosaveService.Delete(item);
            }
        }
        return false;
    }
}
