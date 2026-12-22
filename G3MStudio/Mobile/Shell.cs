using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;

namespace G3MStudio.Mobile;

/// <summary>
/// The single view of the phone and tablet app: the main window at the bottom and every window opened after it on top, kept inside the safe area.
/// A window that sizes to its content (a confirmation, a question) is a card over the dimmed page under it; any other is a full-screen page.
/// </summary>
public sealed class Shell : Panel
{
    private readonly List<Window> _pages = [];

    public Shell(Window main)
    {
        Current = this;
        MenuTouch.Use();
        if (main is MainWindow { Workspaces.Settings: var settings })
        {
            void Orient() => Device.Orient(settings.Current.Orientation);
            settings.Changed += Orient;
            Orient();
        }

        // The short side less a dialog card's margins and frame (80 DIP), so content fits a phone held either way.
        SizeChanged += (_, e) => Core.Settings.UiSizing.FitScreen(e.NewSize.Width, e.NewSize.Height);
        main.Show();
        // Android may end a backgrounded app without warning, so leaving the screen counts as losing focus: a project then saves as its settings ask.
        if (Application.Current?.TryGetFeature<Avalonia.Controls.ApplicationLifetimes.IActivatableLifetime>() is { } lifetime)
        {
            lifetime.Deactivated += (_, e) =>
            {
                if (e.Kind != Avalonia.Controls.ApplicationLifetimes.ActivationKind.Background) return;
                foreach (var page in _pages.ToList()) page.LoseFocus();
                PickedCopies.Flush();
            };
            lifetime.Activated += (_, e) =>
            {
                if (e.Kind == Avalonia.Controls.ApplicationLifetimes.ActivationKind.Background) main.GainFocus();
            };
        }
        AttachedToVisualTree += (_, _) =>
        {
            FollowSafeArea();
            // Android may make a new activity for the same shell; it starts in landscape until told otherwise.
            if (main is MainWindow { Workspaces.Settings: var settings }) Device.Orient(settings.Current.Orientation);
        };
    }

    public static Shell? Current { get; private set; }

    public TopLevel? Root => TopLevel.GetTopLevel(this);

    public Window? Top => _pages.Count > 0 ? _pages[^1] : null;

    internal void Add(Window window)
    {
        _pages.Add(window);
        // The field under a new page keeps focus otherwise, and with it the on-screen keyboard over the dialog. Posted, since a menu that
        // opened the page gives focus back to that field as it closes.
        if (_pages.Count > 1) Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (Top == window) Root?.FocusManager?.Focus(null); }, Avalonia.Threading.DispatcherPriority.Background);
        Children.Add(_pages.Count == 1 ? window : new Frame(window, window.SizeToContent != SizeToContent.Manual));
        ShowTopOnly();
    }

    internal void Remove(Window window)
    {
        if (!_pages.Remove(window)) return;
        var host = Host(window);
        Children.Remove(host);
        (host as Frame)?.Release();
        ShowTopOnly();
    }

    internal void BringToFront(Window window)
    {
        if (!_pages.Remove(window)) return;
        _pages.Add(window);
        var host = Host(window);
        Children.Remove(host);
        Children.Add(host);
        ShowTopOnly();
    }

    /// <summary>The back key or gesture closes the page on top, then Settings; false when there is nothing left to close.</summary>
    public bool Back()
    {
        // A menu, dropdown or flyout closes first: on a single view every popup sits in the overlay layer.
        if (G3MStudio.Theme.OverlayPopups.CloseTop(this)) return true;
        if (_pages.Count > 1)
            _pages[^1].Close();
        else if (_pages.Count == 1 && _pages[0] is MainWindow { OpenSettings: not null } main)
            main.CloseSettings();
        else
            return false;
        return true;
    }

    // Pages under the top one stay out of layout and rendering, except the page a card is shown over.
    private void ShowTopOnly()
    {
        var shown = Children.Count - 1;
        while (shown > 0 && Children[shown] is Frame { IsCard: true }) shown--;
        for (var i = 0; i < Children.Count; i++) Children[i].IsVisible = i >= shown;
    }

    private void FollowSafeArea()
    {
        if (Root is not { } root) return;
        root.BackRequested += OnBack;
        DetachedFromVisualTree += Detach;
        void Detach(object? sender, VisualTreeAttachmentEventArgs e)
        {
            DetachedFromVisualTree -= Detach;
            root.BackRequested -= OnBack;
            root.InsetsManager?.SafeAreaChanged -= Apply;
            root.ScalingChanged -= Apply;
        }
        if (root.InsetsManager is not { } insets) return;
        // A landscape phone is short: the system bars stay hidden until swiped in, which leaves the camera cutout as the safe area.
        insets.IsSystemBarVisible = false;
        // Android reports the safe area in device pixels, and before the first layout the scale is still 1: both changes recompute it.
        void Apply(object? sender, EventArgs e)
        {
            var (padding, scale) = (root.InsetsManager?.SafeAreaPadding ?? default, root.RenderScaling);
            Margin = new Thickness(padding.Left / scale, padding.Top / scale, padding.Right / scale, padding.Bottom / scale);
        }
        Apply(root, EventArgs.Empty);
        insets.SafeAreaChanged += Apply;
        root.ScalingChanged += Apply;
    }

    // A paused app's view is laid out at 0 x 0, and the dock would squeeze its middle column to nothing and keep it that way: skip that pass.
    protected override Size MeasureOverride(Size availableSize) => availableSize.Width < 1 || availableSize.Height < 1 ? availableSize : base.MeasureOverride(availableSize);

    protected override Size ArrangeOverride(Size finalSize) => finalSize.Width < 1 || finalSize.Height < 1 ? finalSize : base.ArrangeOverride(finalSize);

    // Closing the activity on the main window would end the session the next launch then shows again half attached: it goes to the background instead.
    private void OnBack(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!Back()) Device.Leave();
    }

    private static Control Host(Window window) => window.FindLogicalAncestorOfType<Frame>() ?? (Control)window;

    /// <summary>A page or a card: a bar with the back button and the title over the window's content.</summary>
    private sealed class Frame : Panel
    {
        private readonly ContentControl _slot = new();

        public Frame(Window window, bool card)
        {
            IsCard = card;
            var back = new Button { Content = "←", MinWidth = 48, MinHeight = 44, VerticalAlignment = VerticalAlignment.Center };
            back.Click += (_, _) => window.Close();
            var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            title.Bind(TextBlock.TextProperty, window.GetObservable(Window.TitleProperty));
            var bar = new DockPanel { Children = { back, title } };
            DockPanel.SetDock(back, Avalonia.Controls.Dock.Left);
            DockPanel.SetDock(bar, Avalonia.Controls.Dock.Top);
            bar.Classes.Add("mobile-page-bar");
            _slot.Content = card ? new ScrollViewer { Content = window } : window;
            var page = new DockPanel { Children = { bar, _slot } };
            if (!card)
            {
                Children.Add(page);
                return;
            }

            // The dim keeps taps off the page under it: a dialog waits for its answer.
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.Black, 0.55);
            var box = new Border
            {
                Child = page,
                MaxWidth = window.CardWidth,
                Margin = new Thickness(16),
                Padding = new Thickness(4, 0, 4, 8),
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            box.Bind(Border.BackgroundProperty, box.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
            box.Bind(Border.BorderBrushProperty, box.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
            box.BorderThickness = new Thickness(1);
            Children.Add(box);
        }

        public bool IsCard { get; }

        public void Release()
        {
            if (_slot.Content is ScrollViewer scroll) scroll.Content = null;
            _slot.Content = null;
        }
    }
}
