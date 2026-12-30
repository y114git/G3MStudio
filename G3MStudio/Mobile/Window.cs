using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;

namespace G3MStudio;

/// <summary>
/// Android and iOS have no windows. Built for them, this type hides Avalonia's Window inside the G3MStudio namespaces
/// (a type of the enclosing namespace wins over one a using brings in), so every window of the program compiles as it is
/// and opens as a page of the <see cref="Mobile.Shell"/>. Desktop builds never compile this folder.
/// </summary>
public class Window : ContentControl
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<Window, string?>(nameof(Title));
    public static readonly StyledProperty<WindowIcon?> IconProperty = AvaloniaProperty.Register<Window, WindowIcon?>(nameof(Icon));
    public static readonly StyledProperty<SizeToContent> SizeToContentProperty = AvaloniaProperty.Register<Window, SizeToContent>(nameof(SizeToContent));
    public static readonly StyledProperty<bool> CanResizeProperty = AvaloniaProperty.Register<Window, bool>(nameof(CanResize), true);
    public static readonly StyledProperty<bool> ShowInTaskbarProperty = AvaloniaProperty.Register<Window, bool>(nameof(ShowInTaskbar), true);
    public static readonly StyledProperty<bool> TopmostProperty = AvaloniaProperty.Register<Window, bool>(nameof(Topmost));
    public static readonly StyledProperty<WindowState> WindowStateProperty = AvaloniaProperty.Register<Window, WindowState>(nameof(WindowState));
    public static readonly StyledProperty<WindowStartupLocation> WindowStartupLocationProperty = AvaloniaProperty.Register<Window, WindowStartupLocation>(nameof(WindowStartupLocation));

    public static readonly RoutedEvent<RoutedEventArgs> WindowOpenedEvent = RoutedEvent.Register<Window, RoutedEventArgs>("WindowOpened", RoutingStrategies.Direct);

    private TaskCompletionSource<object?>? _result;
    private object? _dialogResult;

    public Window()
    {
        Classes.Add("studioWindow");
    }

    internal double CardWidth { get; private set; } = 560;

    // A page takes the screen: the sizes the desktop code gives a window (840 x 460 for the main window) would push the page past a phone's height.
    static Window()
    {
        // The width a dialog asks for still bounds its card (Shell): a confirmation stays compact on a tablet.
        WidthProperty.OverrideMetadata<Window>(new StyledPropertyMetadata<double>(coerce: (o, v) =>
        {
            if (o is Window window && double.IsFinite(v)) window.CardWidth = v;
            return double.NaN;
        }));
        HeightProperty.OverrideMetadata<Window>(new StyledPropertyMetadata<double>(coerce: (_, _) => double.NaN));
        MinWidthProperty.OverrideMetadata<Window>(new StyledPropertyMetadata<double>(coerce: (_, _) => 0));
        // A field the desktop code gives a minimum wider than a phone would run off the card instead of shrinking.
        MinWidthProperty.OverrideMetadata<Control>(new StyledPropertyMetadata<double>(coerce: (_, v) => Math.Min(v, Core.Settings.UiSizing.ScreenFit)));
        MinHeightProperty.OverrideMetadata<Window>(new StyledPropertyMetadata<double>(coerce: (window, v) =>
        {
            window.SetValue(G3MStudio.Theme.DialogFrame.LeastHeightProperty, v); // the frame keeps the content that high and scrolls it
            return 0;
        }));
    }

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public WindowIcon? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public SizeToContent SizeToContent { get => GetValue(SizeToContentProperty); set => SetValue(SizeToContentProperty, value); }
    public bool CanResize { get => GetValue(CanResizeProperty); set => SetValue(CanResizeProperty, value); }
    public bool ShowInTaskbar { get => GetValue(ShowInTaskbarProperty); set => SetValue(ShowInTaskbarProperty, value); }
    public bool Topmost { get => GetValue(TopmostProperty); set => SetValue(TopmostProperty, value); }
    public WindowState WindowState { get => GetValue(WindowStateProperty); set => SetValue(WindowStateProperty, value); }
    public WindowStartupLocation WindowStartupLocation { get => GetValue(WindowStartupLocationProperty); set => SetValue(WindowStartupLocationProperty, value); }

    public Window? Owner { get; private set; }
    public bool IsActive => Mobile.Shell.Current?.Top == this;
    public bool IsOpen { get; private set; }

    public event EventHandler? Opened;
    public event EventHandler<WindowClosingEventArgs>? Closing;
    public event EventHandler? Closed;
    public event EventHandler? Activated;
    public event EventHandler? Deactivated;

    private TopLevel? Root => TopLevel.GetTopLevel(this) ?? Mobile.Shell.Current?.Root;
    public IStorageProvider StorageProvider => Root?.StorageProvider ?? throw new InvalidOperationException("The window is not shown.");
    public IClipboard? Clipboard => Root?.Clipboard;
    public IFocusManager? FocusManager => Root?.FocusManager;
    public double RenderScaling => Root?.RenderScaling ?? 1;
    public double DesktopScaling => RenderScaling;
    public WindowScreens Screens => new(Root);

    // A page has no place or size of its own: the desktop code that saves and restores them reads these and changes nothing.
    public PixelPoint Position { get; set; }
    public Size ClientSize { get => Bounds.Size; set { } }
#pragma warning disable CA1822 // instance members on the desktop Window
    public Size? FrameSize => null;
    public event EventHandler<PixelPointEventArgs>? PositionChanged { add { } remove { } }
    public event EventHandler? ScalingChanged { add { } remove { } }
#pragma warning restore CA1822

    public void Show() => Open(null);
    public void Show(Window owner) => Open(owner);

    public Task ShowDialog(Window owner) => ShowDialog<object?>(owner);

    public async Task<TResult> ShowDialog<TResult>(Window owner)
    {
        _dialogResult = null;
        _result = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Open(owner);
        var value = await _result.Task;
        return value is TResult typed ? typed : default!;
    }

    public void Activate() => Mobile.Shell.Current?.BringToFront(this);
    public void Hide() => Close();
    internal void LoseFocus() => Deactivated?.Invoke(this, EventArgs.Empty);
    internal void GainFocus() => Activated?.Invoke(this, EventArgs.Empty);

    public void Close(object? dialogResult)
    {
        _dialogResult = dialogResult;
        Close();
    }

    /// <summary>Keeps the answer of an earlier Close(answer), as the desktop Window does: a dialog that fades out closes a second time without one.</summary>
    public void Close()
    {
        if (!IsOpen) return;
        var closing = new WindowClosingEventArgs();
        OnClosing(closing);
        if (closing.Cancel) return;
        IsOpen = false;
        Mobile.Shell.Current?.Remove(this);
        Deactivated?.Invoke(this, EventArgs.Empty);
        OnClosed(EventArgs.Empty);
        _result?.TrySetResult(_dialogResult);
    }

    protected virtual void OnOpened(EventArgs e) => Opened?.Invoke(this, e);
    protected virtual void OnClosed(EventArgs e) => Closed?.Invoke(this, e);
    protected virtual void OnClosing(WindowClosingEventArgs e) => Closing?.Invoke(this, e);

    private void Open(Window? owner)
    {
        if (IsOpen) { Activate(); return; }
        var shell = Mobile.Shell.Current ?? throw new InvalidOperationException("The shell is not ready.");
        Owner = owner;
        IsOpen = true;
        shell.Add(this);
        // Opened follows the first layout, as on the desktop where it follows the window onto the screen: before it, a field of the window cannot take focus.
        if (TopLevel.GetTopLevel(this) is not null) Avalonia.Threading.Dispatcher.UIThread.Post(RaiseOpened, Avalonia.Threading.DispatcherPriority.Loaded);
        else AttachedToVisualTree += OnFirstAttach;
    }

    private void OnFirstAttach(object? sender, VisualTreeAttachmentEventArgs e)
    {
        AttachedToVisualTree -= OnFirstAttach;
        Avalonia.Threading.Dispatcher.UIThread.Post(RaiseOpened, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void RaiseOpened()
    {
        if (!IsOpen) return; // closed before it showed
        OnOpened(EventArgs.Empty);
        RaiseEvent(new RoutedEventArgs(WindowOpenedEvent, this));
        if (IsActive) GainFocus(); // not when another page opened over it meanwhile
    }
}

/// <summary>The stand-in for Avalonia's WindowClosingEventArgs, whose constructor is not public.</summary>
public sealed class WindowClosingEventArgs : EventArgs
{
    public bool Cancel { get; set; }
    public bool IsProgrammatic { get; } = true;
    public WindowCloseReason CloseReason { get; } = WindowCloseReason.WindowClosing;
}

/// <summary>The screens as a page sees them: the device's display.</summary>
public sealed class WindowScreens(TopLevel? root)
{
    public Screen? Primary => root?.Screens?.Primary;
    public IReadOnlyList<Screen> All => root?.Screens?.All ?? [];
    public Screen? ScreenFromWindow(Window window) => root?.Screens?.ScreenFromTopLevel(TopLevel.GetTopLevel(window) ?? root);
}
