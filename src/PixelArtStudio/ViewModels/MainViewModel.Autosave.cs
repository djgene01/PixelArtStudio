using System.IO;
using System.Windows;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Services;

namespace PixelArtStudio.ViewModels;

/// <summary>Autosave and crash recovery. Each open sprite has its own autosave, written by its own session.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Save a recovery copy of unsaved work every few minutes (View menu). Applies to every open sprite.</summary>
    public bool AutosaveEnabled
    {
        get => _settings.AutosaveEnabled;
        set
        {
            foreach (var session in Sessions) session.Autosave.Enabled = value;
            OnPropertyChanged();
            StatusMessage = value
                ? $"Autosave is on: unsaved work is copied every {_settings.AutosaveMinutes} minutes for recovery after a crash."
                : "Autosave is off.";
        }
    }

    /// <summary>
    /// Deletes every open sprite's recovery copy on a clean exit. Uses Close, not Discard: a save still being written
    /// in the background would otherwise recreate its file after the delete.
    /// </summary>
    public void DiscardAutosave()
    {
        foreach (var session in Sessions) session.Autosave.Close();
    }

    /// <summary>
    /// Offers to recover autosaves left by sessions that did not close normally. Each one that is recovered opens in a
    /// tab (the first replaces the blank start-up tab); declined ones are deleted. Stops offering when the tab limit is
    /// reached, so the rest are offered at the next start. Returns true when at least one sprite was recovered.
    /// </summary>
    public bool OfferRecovery()
    {
        bool recovered = false;
        foreach (var item in AutosaveService.FindRecoverable())
        {
            string when = item.Info.SavedUtc.ToLocalTime().ToString("g");
            if (!CanOpenDocument) break;
            if (_dialogs.Ask($"Recover unsaved work on {item.Info.Name} from {when}?", "PixelArtStudio", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            {
                AutosaveService.Delete(item);
                continue;
            }
            try
            {
                var doc = ProjectFile.Load(item.ProjectPath);
                var session = OpenInNewSession(doc, item.Info.OriginalPath, item.Info.Name);
                session.History.MarkUnsaved();
                StatusMessage = $"Recovered {item.Info.Name} from {when}. Save it to keep it.";
                AutosaveService.Delete(item);
                recovered = true;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _dialogs.ShowError($"The recovery copy of {item.Info.Name} could not be read, so it was deleted.\n\n{ex.Message}");
                AutosaveService.Delete(item);
            }
        }
        return recovered;
    }
}
