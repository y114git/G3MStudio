using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio.Tests;

/// <summary>
/// Sweeps desktop and phone/tablet sizes at font scales 1.0 and 1.3 for visual-tree overlaps, clipped controls,
/// scroll-bar/slider collisions, square proportions, density settings, and Help/About community links.
/// Set G3MSTUDIO_LOOK_SHOTS to a folder path to also save rendered PNGs of each sweep view.
/// </summary>
public sealed class LookSweepTests
{
    private static readonly Type[] Interactive = [typeof(Button), typeof(ToggleButton), typeof(CheckBox), typeof(RadioButton), typeof(TextBox), typeof(ComboBox), typeof(NumericUpDown), typeof(Slider), typeof(DropDownButton)];
    private static readonly Type[] Composite = [typeof(ComboBox), typeof(NumericUpDown), typeof(TextBox), typeof(ListBox), typeof(Slider), typeof(AutoCompleteBox), typeof(Expander), typeof(ScrollBar), typeof(ToggleButton), typeof(Button), typeof(CheckBox), typeof(RadioButton), typeof(TabControl), typeof(TreeView)];

    private static readonly string[] AboutLinks = ["AboutTelegram", "AboutDiscord", "AboutBoosty"];
    private const double MinGap = 2;

    private static async Task Settle(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            await Task.Delay(25);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static Rect BoundsIn(Control control, Visual root) => control.TransformToVisual(root) is { } m ? new Rect(default, control.Bounds.Size).TransformToAABB(m) : default;

    // What is left of a control after every ancestor that clips has cut it.
    private static Rect Shown(Control control, Visual root) => control.GetVisualAncestors().OfType<Control>()
        .Where(a => a.ClipToBounds || a is ScrollContentPresenter)
        .Aggregate(BoundsIn(control, root), (rect, clip) => rect.Intersect(BoundsIn(clip, root)));

    // A template part of a composite control, however deep; what a list or an expander holds is checked like anything else.
    private static bool IsPart(Control c) => c.TemplatedParent is Control owner && (Composite.Any(t => t.IsInstanceOfType(owner)) || IsPart(owner));

    private static bool IsInteractive(Control c) => Interactive.Any(t => t.IsInstanceOfType(c)) && c.IsHitTestVisible && c.Opacity > 0 && !IsPart(c) && !c.Classes.Contains("edgeHandle") && !c.Classes.Contains("card");

    private static bool InsideFoldedOrBehindDrawer(Control c) => c.GetVisualAncestors().Any(a =>
        a is StyledElement
        {
            DataContext: Dock.Model.Controls.IToolDock { Proportion: <= Docking.StudioDock.FoldedShare }
                or Dock.Model.Core.IDock { Id: "Centre", Proportion: < 1 - UiSizing.DrawerShare + 0.01 }
        });

    internal static IEnumerable<string> FindOverlapsAndScrollbarCollisions(Window window, string tag)
    {
        // The settings page covers the whole window: what is under it is not on screen.
        var settings = window.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "SettingsHost" && b.IsVisible);
        var items = ((Visual?)settings ?? window).GetVisualDescendants().OfType<Control>()
            .Where(c => c.IsEffectivelyVisible && c.Bounds.Width >= 1 && c.Bounds.Height >= 1 && IsInteractive(c) && !InsideFoldedOrBehindDrawer(c))
            .Select(c => (Control: c, Rect: Shown(c, window)))
            .Where(x => x.Rect.Width >= 1 && x.Rect.Height >= 1)
            .ToList();

        bool Whole((Control Control, Rect Rect) item) => BoundsIn(item.Control, window).Size.NearlyEquals(item.Rect.Size);

        for (var i = 0; i < items.Count; i++)
        {
            for (var j = i + 1; j < items.Count; j++)
            {
                var (a, b) = (items[i], items[j]);
                if (a.Control.IsVisualAncestorOf(b.Control) || b.Control.IsVisualAncestorOf(a.Control)) continue;
                if (InToast(a.Control) != InToast(b.Control)) continue; // a notification floats over the page on purpose
                var near = a.Rect.Inflate(MinGap / 2).Intersect(b.Rect.Inflate(MinGap / 2));
                // A control scrolled partly out of view ends where its viewport does, right against what is beside it.
                if (near.Width > 0.5 && near.Height > 0.5 && Whole(a) && Whole(b) && a.Rect.Intersect(b.Rect) is { Width: <= 1 } or { Height: <= 1 })
                    yield return $"{tag}: touching {Describe(a.Control, a.Rect)} and {Describe(b.Control, b.Rect)}";
                var inter = a.Rect.Intersect(b.Rect);
                if (inter.Width > 1 && inter.Height > 1)
                    yield return $"{tag}: overlap {Describe(a.Control, a.Rect)} and {Describe(b.Control, b.Rect)}";
            }
        }

        // Outside a scroll viewer nothing brings a cut control back into view.
        foreach (var (control, rect) in items.Where(x => !x.Control.GetVisualAncestors().Any(a => a is ScrollContentPresenter)))
        {
            var full = BoundsIn(control, window);
            if (full.Width - rect.Width > 1 || full.Height - rect.Height > 1 || !new Rect(window.Bounds.Size).Inflate(1).Contains(full))
                yield return $"{tag}: cut {Describe(control, full)}, shown {Round(rect)}";
        }

        // An edge handle lies over no panel, control or text.
        foreach (var handle in window.GetVisualDescendants().OfType<Button>().Where(b => settings is null && b.IsEffectivelyVisible && b.Classes.Contains("edgeHandle")))
        {
            var place = BoundsIn(handle, window);
            foreach (var other in window.GetVisualDescendants().OfType<Control>().Where(c => c != handle && (c.Name == "DockHost" || c is TextBlock || IsInteractive(c))
                         && c.IsEffectivelyVisible && !InToast(c) && !handle.IsVisualAncestorOf(c)))
            {
                var inter = place.Intersect(Shown(other, window));
                if (inter.Width > 0.5 && inter.Height > 0.5)
                    yield return $"{tag}: {handle.Name} {Round(place)} over {Describe(other, Shown(other, window))}";
            }
        }

        // Scroll bars must never lie over their ScrollContentPresenter.
        foreach (var scroll in window.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.IsEffectivelyVisible && !InsideFoldedOrBehindDrawer(s)))
        {
            var presenter = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault(p => p.TemplatedParent == scroll);
            if (presenter is null || presenter.Bounds.Width < 1 || presenter.Bounds.Height < 1) continue;
            var view = BoundsIn(presenter, window);
            foreach (var bar in scroll.GetVisualDescendants().OfType<ScrollBar>().Where(b => b.TemplatedParent == scroll && b.IsEffectivelyVisible && b.Bounds.Width >= 1 && b.Bounds.Height >= 1))
            {
                var inter = view.Intersect(BoundsIn(bar, window));
                if (inter.Width > 1 && inter.Height > 1)
                    yield return $"{tag}: {bar.Orientation} ScrollBar lies over content in ScrollViewer '{scroll.Name}' of {scroll.TemplatedParent?.GetType().Name ?? scroll.Parent?.GetType().Name} view {Round(view)} bar {Round(BoundsIn(bar, window))}";
            }
        }
    }

    private static bool InToast(Control c) => c.GetVisualAncestors().Any(a => a is Notifications.ToastHost);

    private static string Describe(Control c, Rect r) => $"{c.GetType().Name} '{c.Name}' [{string.Join(' ', c.Classes)}] {Round(r)}";

    private static string Round(Rect r) => $"({r.X:0},{r.Y:0},{r.Width:0}x{r.Height:0})";

    private static void MaybeShoot(Window window, string fileName)
    {
        var folder = Environment.GetEnvironmentVariable("G3MSTUDIO_LOOK_SHOTS");
        if (string.IsNullOrWhiteSpace(folder) || window.Bounds.Width < 1 || window.Bounds.Height < 1) return;
        Directory.CreateDirectory(folder);
        window.UpdateLayout();
        using var target = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(window.Bounds.Width), (int)Math.Ceiling(window.Bounds.Height)));
        target.Render(window);
        target.Save(Path.Combine(folder, fileName), new PngBitmapEncoderOptions());
    }

    [Theory]
    [InlineData(360, 640, 100, true, "small-phone")]
    [InlineData(360, 640, 130, true, "small-phone-130")]
    [InlineData(360, 780, 100, true, "s25")]
    [InlineData(360, 780, 130, true, "s25-130")]
    [InlineData(412, 915, 100, true, "large-phone")]
    [InlineData(700, 840, 100, true, "fold")]
    [InlineData(800, 1280, 100, true, "tablet-portrait")]
    [InlineData(1280, 800, 100, true, "tablet-landscape")]
    [InlineData(800, 360, 100, true, "landscape-phone")]
    [InlineData(1280, 800, 100, false, "desktop")]
    public Task MainWindowEditorsPanelsAndSettingsHaveNoOverlapsOrScrollbarCollisions(int width, int height, int scale, bool mobile, string name) => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        AppCommands.PretendMobile = mobile;
        if (mobile) UiSizing.FitScreen(width, height, scale / 100.0);
        var window = TabsWorkspaceTests.NewWindow(dir);
        var problems = new List<string>();
        try
        {
            window.Workspaces.Settings.Update(s => s with { UiScale = scale });
            if (mobile) (window.MinWidth, window.MinHeight) = (0, 0);
            (window.Width, window.Height) = (width, height);
            await window.OpenAsync(Corpus.Files(Corpus.Fixtures).First());
            if (mobile) window.Docking.FitPortrait(width < Math.Max(height, UiSizing.PortraitBelow), again: true, width: width);
            await Settle(window);

            var data = window.Workspaces.Current!.Data;
            var sprite = data.Sprites.First(s => s.Textures.Count > 1).Name.Content!;
            window.Docking.OpenTab("resource", ResourceTypes.KeyOf("sprites", sprite), false);
            await Settle(window);
            problems.AddRange(FindOverlapsAndScrollbarCollisions(window, $"{name} sprite"));
            MaybeShoot(window, $"after-{name}-sprite.png");

            // Every other editor, one resource of each type the file has.
            foreach (var type in ResourceTypes.All.Where(t => t.Key != "sprites"))
            {
                if (type.Items(data)?.FirstOrDefault() is not { } item) continue;
                window.Docking.OpenTab("resource", ResourceTypes.KeyOf(type.Key, ResourceTypes.NameOf(item)), false);
                await Settle(window);
                problems.AddRange(FindOverlapsAndScrollbarCollisions(window, $"{name} {type.Key}"));
                MaybeShoot(window, $"after-{name}-{type.Key}.png");
            }

            // Check Output panel open alongside the editor.
            window.Registry.Execute("view.panel.output");
            await Settle(window);
            problems.AddRange(FindOverlapsAndScrollbarCollisions(window, $"{name} output"));
            MaybeShoot(window, $"after-{name}-output.png");

            // Check Settings Appearance & Colors.
            window.ShowSettings();
            await Settle(window);
            problems.AddRange(FindOverlapsAndScrollbarCollisions(window, $"{name} settings-appearance"));
            MaybeShoot(window, $"after-{name}-settings.png");
            double Left(Func<Control, bool> which) => window.OpenSettings!.GetVisualDescendants().OfType<Control>().First(which).TranslatePoint(default, window)!.Value.X;
            if (!mobile && Math.Abs(Left(c => c.Name == "SettingsSearch") - Left(c => c is TextBlock && c.Classes.Contains("accent"))) > 0.5) problems.Add($"{name} settings: the search and the settings start at different places");
            var nav = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "SettingsNav");
            nav.SelectedIndex = 1;
            await Settle(window);
            problems.AddRange(FindOverlapsAndScrollbarCollisions(window, $"{name} settings-colors"));
            window.CloseSettings();

            // Check Welcome and About dialogs at this screen size.
            var welcome = new OnboardingWindow([.. Loc.Current.Languages], "en", "ru", true, true, new OnboardingActions(_ => { }, _ => { }, _ => { }, _ => { }, () => { }));
            welcome.Show(window);
            if (mobile) (welcome.MinWidth, welcome.MinHeight, welcome.Width, welcome.MaxHeight) = (0, 0, Math.Min(520, width - 24), height - 48);
            await Settle(welcome);
            problems.AddRange(FindOverlapsAndScrollbarCollisions(welcome, $"{name} welcome"));
            MaybeShoot(welcome, $"after-{name}-welcome.png");
            welcome.Close();

            var about = new AboutWindow("test-install-id");
            about.Show(window);
            if (mobile) (about.MinWidth, about.MinHeight, about.Width, about.MaxHeight) = (0, 0, Math.Min(440, width - 24), height - 48);
            await Settle(about);
            problems.AddRange(FindOverlapsAndScrollbarCollisions(about, $"{name} about"));
            MaybeShoot(about, $"after-{name}-about.png");
            about.Close();

            var privacy = new PrivacyInfoWindow();
            privacy.Show(window);
            if (mobile) (privacy.MinWidth, privacy.MinHeight, privacy.Width, privacy.MaxHeight) = (0, 0, Math.Min(520, width - 24), height - 48);
            await Settle(privacy);
            problems.AddRange(FindOverlapsAndScrollbarCollisions(privacy, $"{name} privacy"));
            MaybeShoot(privacy, $"after-{name}-privacy.png");
            privacy.Close();
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
            AppCommands.PretendMobile = false;
            UiSizing.ScreenFit = double.PositiveInfinity;
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct()));
    });

    [Theory]
    [InlineData(UiSizing.Compact)]
    [InlineData(UiSizing.Comfortable)]
    [InlineData(UiSizing.Spacious)]
    [InlineData(UiSizing.Touch)]
    public Task SwatchesStaySquareAndAllSevenLanguagesShowInEveryDensity(string density) => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            window.Workspaces.Settings.Update(s => s with { Density = density, UiScale = 100 });
            var welcome = new OnboardingWindow([.. Loc.Current.Languages], "en", "ru", true, true, new OnboardingActions(_ => { }, _ => { }, _ => { }, _ => { }, () => { }));
            welcome.Show(window);
            welcome.Width = 336;
            await Settle(welcome);
            var swatches = welcome.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("Accent_", StringComparison.Ordinal) == true).ToList();
            Assert.Equal(OnboardingWindow.Accents.Length, swatches.Count);
            foreach (var swatch in swatches)
            {
                Assert.Equal(swatch.Bounds.Width, swatch.Bounds.Height, 1.0);
                Assert.True(swatch.TranslatePoint(new Point(swatch.Bounds.Width, 0), welcome)!.Value.X <= welcome.Bounds.Width + 1, $"{density}: swatch {swatch.Name} clipped");
            }

            var list = welcome.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "OnboardingLanguages");
            var last = list.GetVisualDescendants().OfType<ListBoxItem>().Last();
            var lastBottom = last.TranslatePoint(new Point(0, last.Bounds.Height), list)!.Value.Y;
            Assert.True(lastBottom <= list.Bounds.Height + 1, $"{density}: last language clipped ({lastBottom:0} > {list.Bounds.Height:0})");
            welcome.Close();

            window.ShowSettings(1);
            await Settle(window);
            var colorButton = window.GetVisualDescendants().OfType<Button>().First(b => b.Name?.StartsWith("ColorOpen_", StringComparison.Ordinal) == true);
            Assert.Equal(colorButton.Bounds.Width, colorButton.Bounds.Height, 2.0);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task AScrollBarTakesSpaceOnlyWhileThereIsSomethingToScroll() => HeadlessApp.Run(async () =>
    {
        var inner = new StackPanel();
        var box = new Border { Height = 20 };
        inner.Children.Add(box);
        var scroller = new ScrollViewer { Width = 240, Height = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = inner };
        var window = new Window { Width = 260, Height = 160, Content = scroller };
        window.Show();
        await Settle(window);
        var widthBefore = box.Bounds.Width;

        for (var i = 0; i < 20; i++) inner.Children.Add(new Border { Height = 20 });
        await Settle(window);
        var widthAfter = box.Bounds.Width;
        var bar = scroller.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == Avalonia.Layout.Orientation.Vertical).Bounds.Width;
        window.Close();

        Assert.Equal(scroller.Width, widthBefore, 0.5);
        Assert.True(bar > 0);
        Assert.Equal(widthBefore - bar, widthAfter, 0.5);
    });

    [Fact]
    public Task ALowPanelScrollsDownAndNotSideways() => HeadlessApp.Run(async () =>
    {
        var host = new Docking.MinSizeScroller(new Border(), 100, 300);
        var window = new Window { Width = 400, Height = 200, Content = host };
        window.Show();
        await Settle(window);
        var scroll = (ScrollViewer)host.Child!;
        window.Close();

        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        Assert.Equal(scroll.Viewport.Width, scroll.Extent.Width, 0.5);
    });

    [Fact]
    public Task AGrownTouchAreaTakesOnlyWhatShows() => HeadlessApp.Run(async () =>
    {
        var above = new Button { Width = 30, Height = 30 };
        var inView = new Button { Width = 30, Height = 30 };
        var scroll = new ScrollViewer { Height = 100, Content = new StackPanel { Children = { above, new Border { Height = 200 }, inView, new Border { Height = 200 } } } };
        var covered = new Button { Width = 30, Height = 30 };
        var toast = new Border { Width = 60, Height = 60, Background = Avalonia.Media.Brushes.Black };
        var bare = new Button { Width = 30, Height = 30 };
        Canvas.SetTop(scroll, 100);
        Canvas.SetLeft(covered, 150);
        Canvas.SetTop(covered, 20);
        Canvas.SetLeft(toast, 135);
        Canvas.SetTop(toast, 5);
        Canvas.SetLeft(bare, 150);
        Canvas.SetTop(bare, 250);
        var window = new Window { Width = 300, Height = 320, Content = new Canvas { Children = { scroll, covered, toast, bare } } };
        window.Show();
        await Settle(window);
        scroll.Offset = new Vector(0, 230 - 35);
        await Settle(window);
        var shown = BoundsIn(inView, window);
        var gone = BoundsIn(above, window);

        // The button scrolled above the viewport lies over empty space, where nothing may be pressed.
        Assert.True(gone.Bottom < 100);
        Assert.Null(TouchHit.FindNearest(window, gone.Center));
        Assert.Null(TouchHit.FindNearest(window, new Point(toast.Bounds.Center.X, 5 + 3)));
        Assert.Same(bare, TouchHit.FindNearest(window, new Point(146, 265)));
        Assert.Same(inView, TouchHit.FindNearest(window, new Point(shown.Right + 5, shown.Center.Y)));
        window.Close();
    });

    [Fact]
    public void TouchHitDistanceExpandsCompactControlsToFortyFourDp()
    {
        // A 30x30 button at (100, 100) reaches from 93..137 on both axes.
        Assert.NotNull(UiSizing.TouchHitDistance(94, 100, 100, 100, 30, 30));
        Assert.NotNull(UiSizing.TouchHitDistance(115, 136, 100, 100, 30, 30));
        Assert.Null(UiSizing.TouchHitDistance(92, 100, 100, 100, 30, 30));
        // Closer target wins.
        var near = UiSizing.TouchHitDistance(99, 115, 100, 100, 30, 30)!.Value;
        var far = UiSizing.TouchHitDistance(94, 115, 100, 100, 30, 30)!.Value;
        Assert.True(near < far);
    }

    [Fact]
    public Task CommunityLinksAppearInHelpMenuAndAboutDialogAndOpenExactUrls() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var opened = new List<string>();
        var prior = MainWindow.UrlOpener;
        MainWindow.UrlOpener = url => { opened.Add(url); return true; };
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            var helpIds = AppCommands.Menus.Single(m => m.TitleKey == "menu.help").Ids;
            var tgAt = Array.IndexOf(helpIds, "help.telegram");
            Assert.True(tgAt > 0);
            Assert.Equal("-", helpIds[tgAt - 1]);
            Assert.Equal("help.discord", helpIds[tgAt + 1]);
            Assert.Equal("help.boosty", helpIds[tgAt + 2]);
            Assert.Equal("-", helpIds[tgAt + 3]);

            window.Registry.Execute("help.telegram");
            window.Registry.Execute("help.discord");
            window.Registry.Execute("help.boosty");
            Assert.Equal([MainWindow.TelegramUrl, MainWindow.DiscordUrl, MainWindow.BoostyUrl], opened);

            opened.Clear();
            var about = new AboutWindow("id-1");
            about.Show(window);
            await Settle(about);
            foreach (var name in AboutLinks)
                about.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            about.Close();
            Assert.Equal([MainWindow.TelegramUrl, MainWindow.DiscordUrl, MainWindow.BoostyUrl], opened);
            Assert.Equal("https://t.me/y_hometg", MainWindow.TelegramUrl);
        }
        finally
        {
            MainWindow.UrlOpener = prior;
            window.Close();
        }
    });
}
