using Avalonia.Controls;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio;

/// <summary>
/// Asks what to do with a picture that is not the size of the frame it replaces: stretch it into the frame's spot, keep its pixels 1:1 there, or give the frame
/// a spot of the picture's own size (not for a texture page item, which has no frame of its own). Shown only when the sizes differ.
/// When the sprite changes size (here when it grows, or in the second form for new frames of another size) it also asks what the collision and the origin do.
/// </summary>
public sealed class ReplaceSizeWindow : Window
{
    private readonly RadioButton[] _choices;
    private readonly ReplaceSizePolicy[] _policies;
    private readonly CheckBox _remember = new() { Name = "RememberSizeChoice", Content = Loc.Current["replaceSize.remember"] };
    private readonly CheckBox _grow = new() { Name = "GrowSprite", IsChecked = true };
    private readonly ComboBox _collision = new() { Name = "SizeCollision", ItemsSource = new[] { Loc.Current["replaceSize.keepCollision"], Loc.Current["replaceSize.fitCollision"] } };
    private readonly ComboBox _anchor = new() { Name = "SizeAnchor", ItemsSource = new[] { Loc.Current["replaceSize.bottomCenter"], Loc.Current["replaceSize.center"], Loc.Current["replaceSize.topLeft"] } };
    private readonly Grid _sizeRows;

    private ReplaceSizeWindow(SpriteSizeChange current)
    {
        Title = Loc.Current["replaceSize.title"];
        Width = 480;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;
        _collision.SelectedIndex = current.KeepCollision ? 0 : 1;
        _anchor.SelectedIndex = (int)current.Anchor;
        ToolTip.SetTip(_collision, Loc.Current["replaceSize.collisionTip"]);
        ToolTip.SetTip(_anchor, Loc.Current["replaceSize.anchorTip"]);
        _sizeRows = DialogFrame.Form((Loc.Current["replaceSize.collision"], _collision), (Loc.Current["replaceSize.anchor"], _anchor));
        (_choices, _policies) = ([], []);
    }

    public ReplaceSizeWindow(int pictureWidth, int pictureHeight, int frameWidth, int frameHeight, bool ownSize, (int Width, int Height)? spriteSize, SpriteSizeChange? change = null)
        : this(change ?? SpriteSizeChange.Default)
    {
        _policies = [ReplaceSizePolicy.Stretch, ReplaceSizePolicy.Keep, .. ownSize ? [ReplaceSizePolicy.OwnSize] : Array.Empty<ReplaceSizePolicy>()];
        var names = new[] { "Stretch", "Keep", "OwnSize" };
        var keys = new[] { "replaceSize.stretch", "replaceSize.keep", "replaceSize.own" };
        _choices = [.. _policies.Select((p, i) => new RadioButton { Name = "Replace" + names[(int)p - 1], GroupName = "ReplaceSize", Content = Loc.Current[keys[(int)p - 1]], IsChecked = i == 0 })];
        var grows = false;
        if (spriteSize is { } sprite && (pictureWidth > sprite.Width || pictureHeight > sprite.Height))
        {
            grows = true;
            _grow.Content = Loc.Current.Format("replaceSize.grow", ("w", Math.Max(pictureWidth, sprite.Width)), ("h", Math.Max(pictureHeight, sprite.Height)));
        }
        _grow.IsVisible = _sizeRows.IsVisible = false;
        if (grows && ownSize)
        {
            var own = _choices[^1];
            void Show() => _sizeRows.IsVisible = GrowSprite;
            own.IsCheckedChanged += (_, _) => { _grow.IsVisible = own.IsChecked == true; Show(); };
            _grow.IsCheckedChanged += (_, _) => Show();
        }

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock { Text = Loc.Current.Format("replaceSize.message", ("pw", pictureWidth), ("ph", pictureHeight), ("fw", frameWidth), ("fh", frameHeight)), TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        foreach (var choice in _choices) body.Children.Add(choice);
        body.Children.Add(_grow);
        body.Children.Add(_sizeRows);
        Finish(body);
    }

    /// <summary>Asks only what the collision and the origin of a sprite do when new frames give it another size; <paramref name="message"/> names the sizes.</summary>
    public ReplaceSizeWindow(string message, SpriteSizeChange current) : this(current)
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        body.Children.Add(_sizeRows);
        Finish(body);
    }

    private void Finish(StackPanel body)
    {
        body.Children.Add(_remember);
        DialogFrame.Show(this, body,
            [
                DialogFrame.Action(this, Loc.Current["common.ok"], "Ok", () => Close(true), DialogRole.Primary),
                DialogFrame.Cancel(this),
            ], scroll: DialogScroll.Vertical);
    }

    /// <summary>The chosen way, valid after the dialog returned true.</summary>
    public ReplaceSizePolicy Choice => _policies.Length == 0 ? ReplaceSizePolicy.Ask : _policies[Math.Max(0, Array.FindIndex(_choices, c => c.IsChecked == true))];

    public bool Remember => _remember.IsChecked == true;

    /// <summary>True when the sprite should take the picture's size (only offered with the own size and a larger picture).</summary>
    public bool GrowSprite => _grow.IsVisible && _grow.IsChecked == true;

    /// <summary>True when the dialog asked about the collision and the origin (<see cref="SizeChange"/>).</summary>
    public bool AsksSizeChange => _sizeRows.IsVisible;

    /// <summary>What the collision and the origin do when the sprite changes size.</summary>
    public SpriteSizeChange SizeChange => new(_collision.SelectedIndex != 1, (SizeAnchor)Math.Max(0, _anchor.SelectedIndex));

    public async Task<bool> AskAsync(Window owner) => await ShowDialog<bool?>(owner) == true;
}
