using Avalonia.Controls;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using G3MLib.Modding.Resources;
using G3MStudio.Core.Settings;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio;

/// <summary>
/// Asks how the texture pages are packed again and shows, while the choices change, how many pages there are before and after and how large the new ones are.
/// Planning does not change the data file, so the plan on screen is the one that is applied.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The planning token source is cancelled when the window closes; a window is not IDisposable")]
public sealed class RepackWindow : Window
{
    private const int Delay = 300;
    private readonly IReadOnlyList<GameMakerTextureGroupInfo> _groups;
    private readonly Func<RepackChoices, GameMakerTextureGroupInfo?, IProgress<BatchProgress>, CancellationToken, Task<RepackPlan>> _plan;
    private readonly ComboBox _group = new() { Name = "RepackGroup", MinWidth = 220 };
    private readonly ComboBox _size = new() { Name = "RepackSize", MinWidth = 220 };
    private readonly NumericUpDown _border = new() { Name = "RepackBorder", Minimum = 0, Maximum = 16, FormatString = "0", Width = 120 };
    private readonly CheckBox _power = new() { Name = "RepackPower" };
    private readonly TextBlock _summary = new() { Name = "RepackSummary", Classes = { "muted" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _ok;
    private CancellationTokenSource? _running;

    public RepackWindow(IReadOnlyList<GameMakerTextureGroupInfo> groups, RepackChoices last, Func<RepackChoices, GameMakerTextureGroupInfo?, IProgress<BatchProgress>, CancellationToken, Task<RepackPlan>> plan)
    {
        (_groups, _plan) = (groups, plan);
        Title = Loc.Current["textures.title"];
        Width = 500;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _group.ItemsSource = new[] { Loc.Current["textures.groupAll"] }.Concat(groups.Select(g => g.Name?.Content ?? "")).ToList();
        _group.SelectedIndex = 0;
        _size.ItemsSource = RepackChoices.PageSizes.Select(s => s == 0 ? Loc.Current["textures.sizeAuto"] : $"{s} x {s}").ToList();
        _size.SelectedIndex = Math.Max(0, Array.IndexOf(RepackChoices.PageSizes, last.MaxPageSize));
        _border.Value = last.Border;
        _power.Content = Loc.Current["textures.power"];
        _power.IsChecked = last.PowerOfTwo;
        ToolTip.SetTip(_group, Loc.Current["textures.groupTip"]);
        ToolTip.SetTip(_size, Loc.Current["textures.sizeTip"]);
        ToolTip.SetTip(_border, Loc.Current["textures.borderTip"]);
        ToolTip.SetTip(_power, Loc.Current["textures.powerTip"]);
        _group.SelectionChanged += (_, _) => Replan();
        _size.SelectionChanged += (_, _) => Replan();
        _border.ValueChanged += (_, _) => Replan();
        _power.IsCheckedChanged += (_, _) => Replan();
        _ok = DialogFrame.Action(this, Loc.Current["textures.apply"], "RepackOk", () => Close(true), DialogRole.Primary);
        _ok.IsEnabled = false;
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock { Text = Loc.Current["textures.note"], TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        body.Children.Add(DialogFrame.Form(
            (Loc.Current["textures.group"], _group), (Loc.Current["textures.size"], _size), (Loc.Current["textures.border"], _border), (string.Empty, _power), (Loc.Current["textures.planLabel"], _summary)));
        Closed += (_, _) => _running?.Cancel();
        DialogFrame.Show(this, body, [_ok, DialogFrame.Cancel(this, () => Close(false), "RepackCancel")], scroll: DialogScroll.Vertical, dirty: DialogFrame.Snapshot(_group, _size, _border, _power));
        Replan();
    }

    public RepackChoices Choices => new() { MaxPageSize = RepackChoices.PageSizes[Math.Max(0, _size.SelectedIndex)], Border = (int)(_border.Value ?? 0), PowerOfTwo = _power.IsChecked == true };

    /// <summary>The group to pack, or null for every group.</summary>
    public GameMakerTextureGroupInfo? Group => _group.SelectedIndex > 0 ? _groups[_group.SelectedIndex - 1] : null;

    /// <summary>The plan for the choices on screen, or null while it is being made or when planning failed.</summary>
    public RepackPlan? Plan { get; private set; }

    /// <summary>The planning of the last change; a test awaits it.</summary>
    public Task Planning { get; private set; } = Task.CompletedTask;

    private void Replan()
    {
        _running?.Cancel();
        var source = _running = new CancellationTokenSource();
        Plan = null;
        _ok.IsEnabled = false;
        _summary.Text = Loc.Current["textures.planning"];
        Planning = RunAsync(Choices, Group, source.Token);
    }

    // Planning packs every picture of the chosen groups, so a held arrow key waits a moment and plans once, with the last values.
    private async Task RunAsync(RepackChoices choices, GameMakerTextureGroupInfo? group, CancellationToken token)
    {
        try
        {
            await Task.Delay(Delay, token);
            var progress = new Progress<BatchProgress>(p => { if (!token.IsCancellationRequested) _summary.Text = Loc.Current.Format("textures.planningGroups", ("done", p.Done), ("total", p.Total)); });
            var plan = await _plan(choices, group, progress, token);
            token.ThrowIfCancellationRequested();
            Plan = plan;
            _summary.Text = Describe(plan);
            _ok.IsEnabled = plan.GroupCount > 0;
        }
        catch (OperationCanceledException)
        {
            // A newer plan replaced this one; it sets the summary.
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or ArgumentException or AggregateException)
        {
            // A choice the library refuses (a page size smaller than a picture) is told, and OK stays off.
            if (!token.IsCancellationRequested) _summary.Text = (e as AggregateException)?.GetBaseException().Message ?? e.Message;
        }
        catch (OutOfMemoryException)
        {
            // Large pages for many pictures can need more memory than there is; the plan is dropped and OK stays off.
            if (!token.IsCancellationRequested) _summary.Text = Loc.Current.Format("memory.failed", ("name", Loc.Current["memory.opRepack"]));
        }
    }

    internal static string Describe(RepackPlan plan)
    {
        if (plan.GroupCount == 0) return Loc.Current["textures.planNone"];
        var (before, after) = plan.PageCount;
        var sizes = plan.Pages.GroupBy(p => (p.Width, p.Height)).OrderByDescending(g => g.Key.Width * g.Key.Height).Take(6).Select(g => $"{g.Count()} x {g.Key.Width} x {g.Key.Height}");
        return Loc.Current.Format("textures.plan", ("before", before), ("after", after), ("sizes", string.Join(", ", sizes)));
    }

    /// <summary>The choices and the plan on screen, or null on Cancel.</summary>
    public async Task<(RepackChoices Choices, GameMakerTextureGroupInfo? Group, RepackPlan Plan)?> AskAsync(Window owner)
    {
        if (await ShowDialog<bool?>(owner) != true || Plan is not { } plan) return null;
        return (Choices, Group, plan);
    }
}
