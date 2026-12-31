using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace G3MStudio.Mobile;

/// <summary>
/// The single view of the phone and tablet app: the main window at the bottom and every window opened after it on top, kept inside the safe area.
/// A window that sizes to its content (a confirmation, a question) is a card over the dimmed page under it; any other is a full-screen page.
/// </summary>
public sealed class Shell : Panel
{
    private readonly List<Window> _pages = [];
    private Thickness _safeArea;

    public Shell(Window main)
    {
        Current = this;
        Classes.Add("studioShell");
        MenuTouch.Use();
        TouchHit.Use(this);
        if (main is MainWindow { Workspaces.Settings: var settings })
        {
            void Orient() => Device.Orient(settings.Current.Orientation);
            settings.Changed += Orient;
            settings.Changed += UpdateScreenFit;
            Orient();
        }

        SizeChanged += (_, _) => UpdateScreenFit();
        main.Show();
        // Android may end a backgrounded app without warning, so leaving the screen counts as losing focus: a project then saves as its settings ask.
        if (Application.Current?.TryGetFeature<Avalonia.Controls.ApplicationLifetimes.IActivatableLifetime>() is { } lifetime)
        {
            lifetime.Deactivated += (_, e) =>
            {
                if (e.Kind != Avalonia.Controls.ApplicationLifetimes.ActivationKind.Background) return;
                foreach (var page in _pages.ToList()) page.LoseFocus();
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

    /// <summary>Follows a new text size of the system settings; a dialog takes it the next time it opens.</summary>
    public void Rescale()
    {
        (_pages.FirstOrDefault() as MainWindow)?.ApplyScale();
        UpdateScreenFit();
    }

    private void UpdateScreenFit()
    {
        var scale = (_pages.FirstOrDefault() as MainWindow)?.ZoomFactor ?? 1;
        var width = Math.Max(0, Bounds.Width - _safeArea.Left - _safeArea.Right);
        var height = Math.Max(0, Bounds.Height - _safeArea.Top - _safeArea.Bottom);
        Core.Settings.UiSizing.FitScreen(width, height, scale);
    }

    public TopLevel? Root => TopLevel.GetTopLevel(this);

    public Window? Top => _pages.Count > 0 ? _pages[^1] : null;

    internal void Add(Window window)
    {
        Top?.LoseFocus();
        _pages.Add(window);
        // The field under a new page keeps focus otherwise, and with it the on-screen keyboard over the dialog. Posted, since a menu that
        // opened the page gives focus back to that field as it closes. A page that focuses a field of its own as it opens (Go To) gets it back.
        if (_pages.Count > 1)
        {
            InputElement? own = null;
            void OnOwn(object? sender, RoutedEventArgs e) => own = e.Source as InputElement;
            window.AddHandler(GotFocusEvent, OnOwn, RoutingStrategies.Bubble, true);
            Dispatcher.UIThread.Post(() =>
            {
                window.RemoveHandler(GotFocusEvent, OnOwn);
                if (Top == window && (own is null || !own.IsFocused)) Root?.FocusManager?.Focus(own);
            }, DispatcherPriority.Background);
        }

        Children.Add(_pages.Count == 1 ? window : new Frame(window, window.SizeToContent != SizeToContent.Manual));
        ShowTopOnly();
    }

    internal void Remove(Window window)
    {
        var top = Top == window;
        if (!_pages.Remove(window)) return;
        if (window.IsKeyboardFocusWithin) Root?.FocusManager?.Focus(null); // a field taken away with focus leaves the on-screen keyboard open
        var host = Host(window);
        Children.Remove(host);
        (host as Frame)?.Release();
        ShowTopOnly();
        if (top) Top?.GainFocus();
    }

    internal void BringToFront(Window window)
    {
        if (Top == window || !_pages.Contains(window)) return;
        Top?.LoseFocus();
        _pages.Remove(window);
        _pages.Add(window);
        var host = Host(window);
        Children.Remove(host);
        Children.Add(host);
        ShowTopOnly();
        window.GainFocus();
    }

    /// <summary>The back key or gesture closes the page on top, then Settings; false when there is nothing left to close.</summary>
    public bool Back()
    {
        // A menu, dropdown or flyout closes first: on a single view every popup sits in the overlay layer.
        if (G3MStudio.Theme.OverlayPopups.CloseTop(this)) return true;
        if (_pages.Count > 1)
            G3MStudio.Theme.DialogFrame.RequestClose(_pages[^1]); // asks before typed values are lost, as the close button of a desktop window does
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
        // Behind the page too: it shows beside the on-screen keyboard when the page slides up.
        var background = root.Bind(TemplatedControl.BackgroundProperty, root.GetResourceObservable("Bg.Window"));
        root.BackRequested += OnBack;
        root.KeyDown += OnKey;
        root.InputPane?.StateChanged += OnKeyboard;
        root.AddHandler(GotFocusEvent, OnFocus, RoutingStrategies.Bubble, true);
        // The layer of the popups is made when the first one opens.
        var page = this.FindAncestorOfType<VisualLayerManager>();
        var layers = page?.GetVisualChildren() as INotifyCollectionChanged;
        layers?.CollectionChanged += OnLayer;
        void OnLayer(object? sender, NotifyCollectionChangedEventArgs e) => FitPopups(page);
        DetachedFromVisualTree += Detach;
        void Detach(object? sender, VisualTreeAttachmentEventArgs e)
        {
            DetachedFromVisualTree -= Detach;
            background.Dispose();
            layers?.CollectionChanged -= OnLayer;
            root.BackRequested -= OnBack;
            root.KeyDown -= OnKey;
            root.InputPane?.StateChanged -= OnKeyboard;
            root.RemoveHandler(GotFocusEvent, OnFocus);
            root.InsetsManager?.SafeAreaChanged -= Apply;
            root.ScalingChanged -= Apply;
        }
        if (root.InsetsManager is not { } insets) return;
        // A landscape phone is short: the system bars stay hidden until swiped in, which leaves the camera cutout as the safe area.
        insets.IsSystemBarVisible = false;
        // Before the first layout the scale the padding is computed with is still 1: a new scale recomputes it.
        void Apply(object? sender, EventArgs e)
        {
            _safeArea = root.InsetsManager?.SafeAreaPadding ?? default;
            InvalidateMeasure();
            InvalidateArrange();
            UpdateScreenFit();
        }
        Apply(root, EventArgs.Empty);
        insets.SafeAreaChanged += Apply;
        root.ScalingChanged += Apply;
    }

    // The on-screen keyboard covers the lower part of the page (in landscape most of it): the page slides up until the typed field shows above it.
    private double _keyboardTop = double.PositiveInfinity;
    private double _pan;
    private Control? _field;
    private TextInputMethodClient? _typing;

    private void OnKeyboard(object? sender, InputPaneStateEventArgs e)
    {
        _keyboardTop = e.NewState == InputPaneState.Open && e.EndRect.Height > 0 ? e.EndRect.Y : double.PositiveInfinity;
        ShowField();
    }

    private void OnFocus(object? sender, RoutedEventArgs e)
    {
        _typing?.CursorRectangleChanged -= OnCaret;
        _field = e.Source as Control;
        var ask = new TextInputMethodClientRequestedEventArgs { RoutedEvent = TextInputMethodClientRequestedEvent };
        _field?.RaiseEvent(ask);
        _typing = ask.Client;
        _typing?.CursorRectangleChanged += OnCaret;
        OnCaret(sender, e);
    }

    // The caret moves before the layout that follows it.
    private void OnCaret(object? sender, EventArgs e) => Dispatcher.UIThread.Post(ShowField, DispatcherPriority.Loaded);

    private void ShowField()
    {
        if (this.FindAncestorOfType<VisualLayerManager>() is not { } page) return;
        var pan = 0.0;
        if (double.IsFinite(_keyboardTop) && _field is { } field && _typing is { } typing && field.TransformToVisual(page) is { } place)
        {
            var area = new Rect(field.Bounds.Size).TransformToAABB(place);
            // Of a field taller than what shows, such as a code editor, the line with the caret counts.
            if (area.Height > _keyboardTop - 16 && typing.TextViewVisual?.TransformToVisual(page) is { } text) area = typing.CursorRectangle.TransformToAABB(text);
            pan = Core.Settings.UiSizing.KeyboardPan(area.Top - 8, area.Bottom + 8, _keyboardTop, _pan);
        }

        if (Math.Abs(pan - _pan) >= 0.5)
        {
            foreach (var host in Popups(page)?.Children.OfType<OverlayPopupHost>() ?? []) Canvas.SetTop(host, Canvas.GetTop(host) + _pan - pan);
            _pan = pan;
            page.RenderTransform = pan > 0 ? new TranslateTransform(0, -pan) : null;
        }

        FitPopups(page);
    }

    private static Canvas? Popups(Visual page) => page.GetVisualChildren().OfType<Canvas>().FirstOrDefault(l => l.GetType().Name == "PopupOverlayLayer");

    // A popup gets its place on the screen, not on the page: its layer stays where it is when the page slides up, and ends where the keyboard starts.
    private void FitPopups(Visual? page)
    {
        if (page is null || Popups(page) is not { } layer) return;
        layer.RenderTransform = _pan > 0 ? new TranslateTransform(0, _pan) : null;
        layer.Margin = new Thickness(0, 0, 0, Math.Max(0, page.Bounds.Height - _keyboardTop));
    }

    /// <summary>The height (in the units of <paramref name="view"/>) a popup can have above or below <paramref name="line"/> of <paramref name="view"/>, whichever is more, without going under the keyboard.</summary>
    internal double RoomBeside(Visual view, Rect line)
    {
        if (this.FindAncestorOfType<VisualLayerManager>() is not { } page || view.TransformToVisual(page) is not { } place) return double.PositiveInfinity;
        var at = line.TransformToAABB(place).Translate(new Vector(0, -_pan));
        return Math.Max(at.Top - _safeArea.Top, Math.Min(page.Bounds.Height, _keyboardTop) - _safeArea.Bottom - at.Bottom) / place.M22;
    }

    // A paused app's view is laid out at 0 x 0, and the dock would squeeze its middle column to nothing and keep it that way: skip that pass.
    // The shell itself fills the full screen with Bg.Window so the safe area never shows black strips; each page stays inside the safe area.
    protected override Size MeasureOverride(Size availableSize)
    {
        if (availableSize.Width < 1 || availableSize.Height < 1) return availableSize;
        var inner = availableSize.Deflate(_safeArea);
        foreach (var child in Children)
        {
            if (child is Frame { IsCard: true } card)
            {
                card.SafeArea = _safeArea;
                card.Measure(availableSize);
            }
            else child.Measure(inner);
        }

        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (finalSize.Width < 1 || finalSize.Height < 1) return finalSize;
        var inner = new Rect(finalSize).Deflate(_safeArea);
        foreach (var child in Children)
        {
            if (child is Frame { IsCard: true } card)
            {
                card.SafeArea = _safeArea;
                card.Arrange(new Rect(finalSize));
            }
            else child.Arrange(inner);
        }

        return finalSize;
    }

    // Closing the activity on the main window would end the session the next launch then shows again half attached: it goes to the background instead.
    private void OnBack(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!Back()) MainWindow.LeaveApp();
    }

    // The back key arrives as Escape first. After typing, Android may keep the rest of the press to itself, so an open page takes it here.
    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled && _pages.Count > 1) e.Handled = Back();
    }

    private static Control Host(Window window) => window.FindLogicalAncestorOfType<Frame>() ?? (Control)window;

    /// <summary>A page or a card: a bar with the back button and the title over the window's content.</summary>
    private sealed class Frame : Panel
    {
        private readonly ContentControl _slot = new();
        private readonly Border? _box;

        public Frame(Window window, bool card)
        {
            IsCard = card;
            var back = new Button
            {
                Content = G3MStudio.Theme.GlyphIcons.Chevron(Orientation.Horizontal, false),
                Classes = { "icon", "ghost" },
                MinWidth = 34,
                MinHeight = 32,
                VerticalAlignment = VerticalAlignment.Center,
            };
            back.Click += (_, _) => G3MStudio.Theme.DialogFrame.RequestClose(window);
            var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            title.Bind(TextBlock.TextProperty, window.GetObservable(Window.TitleProperty));
            var bar = new DockPanel { Children = { back, title } };
            DockPanel.SetDock(back, Avalonia.Controls.Dock.Left);
            var header = new Border { Child = bar, Padding = new Thickness(8, 6) };
            header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Border.Subtle"));
            header.Bind(Border.BorderThicknessProperty, header.GetResourceObservable("Border.Bottom"));
            DockPanel.SetDock(header, Avalonia.Controls.Dock.Top);
            header.Classes.Add("mobile-page-bar");
            // DialogFrame and GoToWindow scroll their own body so action buttons stay pinned at the bottom of the card.
            var ownScroll = window.GetLogicalDescendants().OfType<ScrollViewer>().Any(s => s.Name is "DialogScroll" or "GoToScroll");
            _slot.Content = card && !ownScroll ? new ScrollViewer { Content = window } : window;
            var page = new DockPanel { Children = { header, _slot } };
            page.Bind(Panel.BackgroundProperty, page.GetResourceObservable("Bg.Window"));
            if (!card)
            {
                Children.Add(page);
                return;
            }

            // The dim keeps taps off the page under it: a dialog waits for its answer.
            Background = new SolidColorBrush(Colors.Black, 0.55);
            var box = _box = new Border
            {
                Child = page,
                MaxWidth = window.CardWidth,
                Margin = new Thickness(12),
                ClipToBounds = true,
                HorizontalAlignment = window.SizeToContent == SizeToContent.Height ? HorizontalAlignment.Stretch : HorizontalAlignment.Center, // a fixed width does not follow the content
                VerticalAlignment = VerticalAlignment.Center,
            };
            box.Bind(Border.BackgroundProperty, box.GetResourceObservable("Bg.Window"));
            box.Bind(Border.BorderBrushProperty, box.GetResourceObservable("Border.Subtle"));
            box.Bind(Border.CornerRadiusProperty, box.GetResourceObservable("Radius.Window"));
            box.BorderThickness = new Thickness(1);
            Children.Add(box);
        }

        public bool IsCard { get; }

        public Thickness SafeArea
        {
            set => _box?.Margin = new Thickness(value.Left + 12, value.Top + 12, value.Right + 12, value.Bottom + 12);
        }

        public void Release()
        {
            if (_slot.Content is ScrollViewer scroll) scroll.Content = null;
            _slot.Content = null;
        }
    }
}
