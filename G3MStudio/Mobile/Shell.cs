using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace G3MStudio.Mobile;

/// <summary>The single view of the phone and tablet app: the main window at the bottom and every window opened after it as a full-screen page on top, kept inside the safe area.</summary>
public sealed class Shell : Panel
{
    private readonly List<Window> _pages = [];

    public Shell(Window main)
    {
        Current = this;
        main.Show();
        AttachedToVisualTree += (_, _) => FollowSafeArea();
    }

    public static Shell? Current { get; private set; }

    public TopLevel? Root => TopLevel.GetTopLevel(this);

    public Window? Top => _pages.Count > 0 ? _pages[^1] : null;

    internal void Add(Window window)
    {
        // Sizes made for a desktop window do not fit a phone: the page takes the screen.
        window.ClearValue(WidthProperty);
        window.ClearValue(HeightProperty);
        window.ClearValue(MinWidthProperty);
        window.ClearValue(MinHeightProperty);
        _pages.Add(window);
        Children.Add(_pages.Count == 1 ? window : new Frame(window));
        ShowTopOnly();
    }

    internal void Remove(Window window)
    {
        if (!_pages.Remove(window)) return;
        var host = Host(window);
        Children.Remove(host);
        if (host is Frame frame) frame.Child = null;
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

    /// <summary>The back key or gesture closes the page on top; on the main window it is left to the system.</summary>
    public bool Back()
    {
        if (_pages.Count < 2) return false;
        _pages[^1].Close();
        return true;
    }

    // Pages under the top one stay out of layout and rendering.
    private void ShowTopOnly()
    {
        for (var i = 0; i < Children.Count; i++) Children[i].IsVisible = i == Children.Count - 1;
    }

    private void FollowSafeArea()
    {
        if (Root is not { } root) return;
        root.BackRequested -= OnBack;
        root.BackRequested += OnBack;
        if (root.InsetsManager is not { } insets) return;
        // A landscape phone is short: the system bars stay hidden until swiped in, which leaves the camera cutout as the safe area.
        insets.IsSystemBarVisible = false;
        // Android reports the safe area in device pixels, and before the first layout the scale is still 1: both changes recompute it.
        void Apply()
        {
            var (padding, scale) = (insets.SafeAreaPadding, root.RenderScaling);
            Margin = new Thickness(padding.Left / scale, padding.Top / scale, padding.Right / scale, padding.Bottom / scale);
        }
        Apply();
        insets.SafeAreaChanged += (_, _) => Apply();
        root.ScalingChanged += (_, _) => Apply();
    }

    private void OnBack(object? sender, RoutedEventArgs e) => e.Handled = Back();

    private static Control Host(Window window) => window.Parent as Frame ?? (Control)window;

    /// <summary>A page: a bar with the back button and the title over the window's content.</summary>
    private sealed class Frame : DockPanel
    {
        public Frame(Window window)
        {
            var back = new Button { Content = "←", MinWidth = 48, MinHeight = 44, VerticalAlignment = VerticalAlignment.Center };
            back.Click += (_, _) => window.Close();
            var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            title.Bind(TextBlock.TextProperty, window.GetObservable(Window.TitleProperty));
            var bar = new DockPanel { Children = { back, title } };
            DockPanel.SetDock(back, Avalonia.Controls.Dock.Left);
            SetDock(bar, Avalonia.Controls.Dock.Top);
            bar.Classes.Add("mobile-page-bar");
            Children.Add(bar);
            Child = window;
        }

        public Window? Child
        {
            get;
            set
            {
                if (field is not null) Children.Remove(field);
                field = value;
                if (value is not null) Children.Add(value);
            }
        }
    }
}
