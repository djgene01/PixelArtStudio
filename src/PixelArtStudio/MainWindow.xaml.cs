using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using PixelArtStudio.Services;
using PixelArtStudio.Tools;
using PixelArtStudio.ViewModels;

namespace PixelArtStudio;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    /// <summary>Scroll position of each tab's canvas, so switching back returns to where the user was.</summary>
    private readonly Dictionary<int, Point> _scrollByTab = [];

    /// <summary>The tab whose canvas scroll position the scroller currently shows.</summary>
    private int _scrolledTab = -1;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel(new DialogService());
        DataContext = _vm;
        PixelView.Editor = _vm;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.SessionShowing += OnSessionShowing;
        _vm.SessionShown += OnSessionShown;
        Loaded += (_, _) =>
        {
            UpdateViewportSize();
            _vm.ZoomFitCommand.Execute(null);
        };
    }

    public MainViewModel ViewModel => _vm;

    public void OpenFile(string path) => _vm.OpenPath(path);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.ActiveFrameIndex) or "" && FramesList.SelectedItem is { } item)
            FramesList.ScrollIntoView(item);
    }

    /// <summary>Before another tab is shown: remember where this tab's canvas is scrolled to.</summary>
    private void OnSessionShowing(DocumentSession next)
    {
        if (_scrolledTab >= 0) _scrollByTab[_scrolledTab] = new Point(CanvasScroller.HorizontalOffset, CanvasScroller.VerticalOffset);
    }

    /// <summary>After a tab is shown: bring back its scroll position and make its tab visible in the strip.</summary>
    private void OnSessionShown(DocumentSession session)
    {
        _scrolledTab = session.Id;
        // The canvas lays out its new size after this call; restore once that has happened.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var offset = _scrollByTab.GetValueOrDefault(session.Id);
            CanvasScroller.ScrollToHorizontalOffset(offset.X);
            CanvasScroller.ScrollToVerticalOffset(offset.Y);
            if (TabItems.ItemContainerGenerator.ContainerFromItem(session) is FrameworkElement tab) tab.BringIntoView();
        });
    }

    /// <summary>The tab strip scrolls sideways with the wheel.</summary>
    private void OnTabStripWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroller.ScrollToHorizontalOffset(TabScroller.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_vm.ConfirmCloseAll()) e.Cancel = true;
    }

    private void OnExit(object sender, RoutedEventArgs e) => Close();

    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is MenuItem { DataContext: string path } item && !ReferenceEquals(item, sender))
            _vm.OpenRecentCommand.Execute(path);
    }

    /// <summary>Clicking into a text box in a list row (layer or colour cycle) selects that row.</summary>
    private void OnLayerItemFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is ListBoxItem item) item.IsSelected = true;
    }

    /// <summary>Hovering a cycle row limits the slot view to that cycle.</summary>
    private void OnCycleRowMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CycleViewModel cycle }) _vm.SlotViewCycle = cycle.Index;
    }

    private void OnCycleRowMouseLeave(object sender, MouseEventArgs e) => _vm.SlotViewCycle = -1;

    private void OnCanvasScrollerSizeChanged(object sender, SizeChangedEventArgs e) => UpdateViewportSize();

    private void UpdateViewportSize() => _vm.ViewportSize = new Size(CanvasScroller.ActualWidth, CanvasScroller.ActualHeight);

    /// <summary>Ctrl+wheel zooms around the cursor; Shift+wheel scrolls sideways.</summary>
    private void OnCanvasWheel(object sender, MouseWheelEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (modifiers.HasFlag(ModifierKeys.Control))
        {
            PixelView.ZoomAround(e.GetPosition(PixelView), e.Delta > 0);
            e.Handled = true;
        }
        else if (modifiers.HasFlag(ModifierKeys.Shift))
        {
            CanvasScroller.ScrollToHorizontalOffset(CanvasScroller.HorizontalOffset - e.Delta);
            e.Handled = true;
        }
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (e.Key == Key.Space) PixelView.SpaceHeld = false;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        bool typing = Keyboard.FocusedElement is TextBoxBase;

        // Enter in a text box applies the value without having to leave the box.
        if (typing && key == Key.Enter && Keyboard.FocusedElement is TextBox box)
        {
            BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.UpdateSource();
            e.Handled = true;
            return;
        }

        if (key == Key.Space && !typing)
        {
            PixelView.SpaceHeld = true;
            e.Handled = true;
            return;
        }

        ICommand? command = null;
        if (modifiers == ModifierKeys.Control)
        {
            command = key switch
            {
                Key.N => _vm.NewCommand,
                Key.O => _vm.OpenCommand,
                Key.S => _vm.SaveCommand,
                Key.E => _vm.ExportCommand,
                Key.M => _vm.ShowModelCommand,
                Key.Z when !typing => _vm.UndoCommand,
                Key.Y when !typing => _vm.RedoCommand,
                Key.C when !typing => _vm.CopyCommand,
                Key.X when !typing => _vm.CutCommand,
                Key.V when !typing => _vm.PasteCommand,
                Key.A when !typing => _vm.SelectAllCommand,
                Key.D when !typing => _vm.DeselectCommand,
                Key.OemPlus or Key.Add => _vm.ZoomInCommand,
                Key.OemMinus or Key.Subtract => _vm.ZoomOutCommand,
                Key.D0 or Key.NumPad0 => _vm.ZoomFitCommand,
                Key.D1 or Key.NumPad1 => _vm.ZoomActualCommand,
                Key.G when !typing => _vm.ToggleGridCommand,
                Key.W when !typing => _vm.CloseTabCommand,
                Key.Tab => _vm.NextTabCommand,
                _ => null,
            };
        }
        else if (modifiers == ModifierKeys.Shift && key == Key.F6)
        {
            command = _vm.ToggleCycleSlotsCommand;
        }
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            command = key switch
            {
                Key.S => _vm.SaveAsCommand,
                Key.Z when !typing => _vm.RedoCommand,
                Key.Tab => _vm.PreviousTabCommand,
                _ => null,
            };
        }
        else if (modifiers == ModifierKeys.None && !typing)
        {
            ToolKind? tool = key switch
            {
                Key.B => ToolKind.Pencil,
                Key.E => ToolKind.Eraser,
                Key.G => ToolKind.Fill,
                Key.I => ToolKind.Eyedropper,
                Key.L => ToolKind.Line,
                Key.U => ToolKind.Rectangle,
                Key.O => ToolKind.Ellipse,
                Key.M => ToolKind.Select,
                Key.H => ToolKind.Dither,
                Key.D => ToolKind.Gradient,
                Key.T => ToolKind.Text,
                Key.W => ToolKind.Flow,
                _ => null,
            };
            if (tool is { } t)
            {
                _vm.CurrentTool = t;
                e.Handled = true;
                return;
            }

            // Arrow keys nudge the selection while the canvas has focus (lists keep their own arrow navigation).
            (int Dx, int Dy)? nudge = key switch
            {
                Key.Left => (-1, 0),
                Key.Right => (1, 0),
                Key.Up => (0, -1),
                Key.Down => (0, 1),
                _ => null,
            };
            bool canvasFocused = Keyboard.FocusedElement is null or Window || ReferenceEquals(Keyboard.FocusedElement, PixelView);
            if (nudge is { } step && canvasFocused && _vm.NudgeSelection(step.Dx, step.Dy))
            {
                e.Handled = true;
                return;
            }

            // The flow tool's guides: Backspace removes the last, Esc clears them, Enter fills along them.
            if (_vm.CurrentTool == ToolKind.Flow && _vm.FlowStrokes.Count > 0)
            {
                command = key switch
                {
                    Key.Back => _vm.RemoveLastFlowStrokeCommand,
                    Key.Escape => _vm.ClearFlowStrokesCommand,
                    Key.Enter => _vm.ApplyFlowFillCommand,
                    _ => null,
                };
            }

            // The bone tool's bones: Backspace removes the last, Esc clears them, Enter bakes the sway.
            if (_vm.CurrentTool == ToolKind.Bone && _vm.BoneStrokes.Count > 0)
            {
                command = key switch
                {
                    Key.Back => _vm.RemoveLastBoneCommand,
                    Key.Escape => _vm.ClearBonesCommand,
                    Key.Enter => _vm.BakeWindSwayCommand,
                    _ => null,
                };
            }

            command ??= key switch
            {
                Key.P or Key.F5 => _vm.TogglePlayCommand,
                Key.F6 => _vm.ToggleCyclePreviewCommand,
                Key.X => _vm.SwapColorsCommand,
                Key.OemOpenBrackets => _vm.BrushSmallerCommand,
                Key.OemCloseBrackets => _vm.BrushBiggerCommand,
                Key.OemComma => _vm.PreviousFrameCommand,
                Key.OemPeriod => _vm.NextFrameCommand,
                Key.Delete or Key.Back => _vm.DeleteSelectionCommand,
                Key.Escape => _vm.DeselectCommand,
                Key.Enter => _vm.CommitSelectionCommand,
                _ => null,
            };
        }

        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
            e.Handled = true;
        }
    }
}
