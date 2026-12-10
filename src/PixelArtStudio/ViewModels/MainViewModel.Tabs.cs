using CommunityToolkit.Mvvm.Input;

namespace PixelArtStudio.ViewModels;

/// <summary>The tab strip: switching, closing and cycling through the open sprites.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Raised just before another tab is shown, while the previous tab's view is still in place.</summary>
    public event Action<DocumentSession>? SessionShowing;

    /// <summary>Raised after a tab has been shown and the editor lists, canvas and title are up to date.</summary>
    public event Action<DocumentSession>? SessionShown;

    /// <summary>The tab strip's click handler: shows that tab.</summary>
    [RelayCommand]
    private void ActivateTab(DocumentSession? session)
    {
        if (session != null) ActivateSession(session);
    }

    /// <summary>Closes a tab, asking about unsaved changes first; with no tab given, closes the active one.</summary>
    [RelayCommand]
    private void CloseTab(DocumentSession? session)
    {
        CloseSession(session ?? ActiveSession);
    }

    [RelayCommand]
    private void NextTab() => CycleTab(1);

    [RelayCommand]
    private void PreviousTab() => CycleTab(-1);

    private void CycleTab(int step)
    {
        if (Sessions.Count < 2) return;
        int index = (Sessions.IndexOf(ActiveSession) + step + Sessions.Count) % Sessions.Count;
        ActivateSession(Sessions[index]);
    }
}
