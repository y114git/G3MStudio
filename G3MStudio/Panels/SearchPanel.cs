using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Core.Workspace;
using G3MStudio.Explorer;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio.Panels;

/// <summary>
/// Find and replace in all code. Matches are grouped by code entry and stream in while the query is typed; each shows its line number, the line with
/// the match marked and the lines around it. With the replace box open every row shows what would change and has a check box. A double click or
/// Enter asks the window to open the entry at the match.
/// </summary>
public sealed class SearchPanel : UserControl
{
    private const int HistorySize = 20;

    private readonly MarkText _toggleMark = new() { Text = MarkText.Closed };
    private readonly Button _toggle = new Button { Name = "SearchReplaceToggle", Padding = new Thickness(6, 2), VerticalAlignment = VerticalAlignment.Top }.Labeled("search.replaceToggle");
    private readonly TextBox _query = new TextBox { Name = "SearchQuery" }.Tr(TextBox.PlaceholderTextProperty, "search.placeholder").Labeled("search.placeholder");
    private readonly CheckBox _case = new CheckBox { Name = "SearchCase" }.Tr(ContentControl.ContentProperty, "search.case");
    private readonly CheckBox _regex = new CheckBox { Name = "SearchRegex" }.Tr(ContentControl.ContentProperty, "search.regex").Tr(ToolTip.TipProperty, "search.regexTip");
    private readonly CheckBox _word = new CheckBox { Name = "SearchWord" }.Tr(ContentControl.ContentProperty, "search.word");
    private readonly CheckBox _preserve = new CheckBox { Name = "SearchPreserveCase" }.Tr(ContentControl.ContentProperty, "search.preserveCase");
    private readonly ComboBox _scope = new() { Name = "SearchScope" };
    private readonly TextBox _files = new TextBox { Name = "SearchFiles" }.Tr(TextBox.PlaceholderTextProperty, "search.files").Labeled("search.files");
    private readonly TextBox _replace = new TextBox { Name = "SearchReplace" }.Tr(TextBox.PlaceholderTextProperty, "search.replacePlaceholder").Labeled("search.replacePlaceholder");
    private readonly Button _replaceOne = new Button { Name = "SearchReplaceOne" }.Tr(ContentControl.ContentProperty, "search.replaceOne");
    private readonly Button _replaceAll = new Button { Name = "SearchReplaceAll" }.Tr(ContentControl.ContentProperty, "search.replaceAll");
    private readonly TextBlock _confirmText = new() { Name = "SearchConfirm", TextWrapping = TextWrapping.Wrap };
    private readonly Button _confirmYes = new Button { Name = "SearchConfirmYes" }.Tr(ContentControl.ContentProperty, "search.confirmYes");
    private readonly Button _confirmNo = new Button { Name = "SearchConfirmNo" }.Tr(ContentControl.ContentProperty, "explorer.cancel");
    private readonly Button _run = new Button { Name = "SearchRun" }.Tr(ContentControl.ContentProperty, "search.run");
    private readonly Button _cancel = new Button { Name = "SearchCancel", IsVisible = false }.Tr(ContentControl.ContentProperty, "explorer.cancel");
    private readonly TextBlock _error = new TextBlock { Name = "SearchError", TextWrapping = TextWrapping.Wrap }.HideWhenEmpty();
    private readonly TextBlock _status = new() { Name = "SearchStatus", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _results = new() { Name = "SearchResults" };
    private readonly StackPanel _replaceRow;
    private readonly StackPanel _confirmRow;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _flush = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly ConcurrentQueue<IReadOnlyList<CodeHit>> _arrived = new();
    private readonly Queue<CodeHit> _pending = new(); // taken from _arrived, shown a chunk per tick
    private const int ChunkRows = 50;
    private static readonly TimeSpan BusyDelay = TimeSpan.FromMilliseconds(150);
    private readonly SearchResultList _list = new();
    private readonly List<string> _history = [];
    private RowCollection _rows = new();
    private Workspace? _workspace;
    private Action? _cancelRunning;
    private CodeSearchOptions? _planned;
    private (int Done, int Total) _progress;
    private int _context = 1, _maxResults = 5000, _extra, _historyAt = -1;
    private bool _live = true, _synced, _navigating, _applying, _busy, _swapPending;
    private Workspace? _watched;
    private readonly Action _onEdited;
    private string _draft = "";

    public SearchPanel()
    {
        foreach (var (key, scope) in new[] { ("search.scopeAll", "all"), ("search.scopeCurrent", "current"), ("search.scopeSelected", "selected"), ("search.scopeObjects", "objects"), ("search.scopeScripts", "scripts"), ("search.scopeRooms", "rooms") })
            _scope.Items.Add(new ComboBoxItem { Tag = scope }.Tr(ContentControl.ContentProperty, key));
        _scope.SelectedIndex = 0;
        Avalonia.Automation.AutomationProperties.SetName(_scope, Loc.Current["search.scope"]);
        _results.ItemsSource = _rows;
        _results.ItemTemplate = new FuncDataTemplate<SearchRow>((row, _) => View(row));
        _debounce.Tick += (_, _) => { _debounce.Stop(); RunAsync(explicitRun: false).Forget("search"); };
        _onEdited = () =>
        {
            // The text moved under the listed lines: search again instead of opening a line that is no longer there. A replace of our own refreshes the list itself.
            if (_applying || !_live || string.IsNullOrEmpty(_query.Text)) return;
            if (Dispatcher.UIThread.CheckAccess()) { _debounce.Stop(); _debounce.Start(); }
            else Dispatcher.UIThread.Post(() => { _debounce.Stop(); _debounce.Start(); });
        };
        _flush.Tick += (_, _) => Flush();

        _toggle.Content = _toggleMark;
        _toggle.Click += (_, _) => ReplaceMode = !ReplaceMode;
        _replaceOne.Click += async (_, _) => await ReplaceOneAsync();
        _replaceAll.Click += (_, _) => AskReplaceAll();
        _confirmYes.Click += async (_, _) => await ReplaceAllAsync();
        _run.Click += async (_, _) => await RunAsync();
        _cancel.Click += (_, _) => _cancelRunning?.Invoke();

        // Every change of the query or an option searches again after a short pause; the pause restarts on each key.
        _query.TextChanged += (_, _) =>
        {
            if (!_navigating) (_historyAt, _draft) = (-1, _query.Text ?? "");
            Changed(forgetChoices: true);
        };
        foreach (var box in new[] { _case, _word, _regex }) box.IsCheckedChanged += (_, _) => Changed(forgetChoices: true);
        _preserve.IsCheckedChanged += (_, _) => Changed(false);
        _scope.SelectionChanged += (_, _) => Changed(forgetChoices: true);
        _files.TextChanged += (_, _) => Changed(forgetChoices: true);
        _replace.TextChanged += (_, _) => Changed(false);
        _query.GotFocus += (_, _) => _synced = false; // the editors may have changed while the panel was not in use
        _query.LostFocus += (_, _) => Remember();
        _query.KeyDown += OnQueryKey;
        _files.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await RunAsync(); } };
        _replace.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.KeyModifiers.HasFlag(KeyModifiers.Alt)) AskReplaceAll(); else await ReplaceOneAsync();
        };
        _results.DoubleTapped += (_, _) => OpenSelected();
        _results.KeyDown += OnResultsKey;
        KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != Key.F4) return;
            e.Handled = true;
            Step(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
        };

        // Open, Copy and Copy all (UTMT-SRCH-02); a hit opens as a tab of its own, never as a preview that the next click replaces.
        MenuItem Item(string key, Action run)
        {
            var item = new MenuItem().Tr(MenuItem.HeaderProperty, key);
            item.Click += (_, _) => run();
            return item;
        }

        string Line(CodeHit hit) => $"{hit.Entry}({hit.Line})  {hit.Text}";
        void Copy(string text) { if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) _ = clipboard.SetTextAsync(text); }
        _results.ContextMenu = new ContextMenu
        {
            ItemsSource = new[]
            {
                Item("search.open", OpenSelected),
                Item("search.copy", () => { if (SelectedHit is { } hit) Copy(Line(hit)); }),
                Item("search.copyAll", () => Copy(string.Join(Environment.NewLine, Hits.Select(Line)))),
            },
        };

        // Wrap panels: in a narrow dock the rows break into lines instead of being cut off.
        var options = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { _case, _word, _regex } };
        var scopeRow = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { _scope } };
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { _run, _cancel } };
        var queryRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_toggle, Avalonia.Controls.Dock.Left);
        _toggle.Margin = new Thickness(0, 0, 4, 0);
        queryRow.Children.Add(_toggle);
        queryRow.Children.Add(_query);
        _replaceRow = new StackPanel { IsVisible = false, Children = { _replace, new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { _preserve, _replaceOne, _replaceAll } } } };
        _confirmRow = new StackPanel { IsVisible = false, Children = { _confirmText, new WrapPanel { ItemSpacing = 8, Children = { _confirmYes, _confirmNo } } } };
        _confirmNo.Click += (_, _) => _confirmRow.IsVisible = false;
        var layout = new DockPanel { Margin = new Thickness(8) };
        // The stack gives every row the default gap; the list fills what is left.
        var head = new StackPanel { Children = { queryRow, options, scopeRow, _files, _replaceRow, _confirmRow, actions, _error, _status } };
        // In a short dock the options scroll instead of pushing the list and the buttons out of view; the list keeps at least 40%.
        var headScroll = new ScrollViewer { Content = head, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        DockPanel.SetDock(headScroll, Avalonia.Controls.Dock.Top);
        layout.Children.Add(headScroll);
        layout.SizeChanged += (_, e) => headScroll.MaxHeight = Math.Max(100, e.NewSize.Height * 0.6);
        _results.Margin = new Thickness(0, 4, 0, 0);
        layout.Children.Add(_results);
        Content = layout;
        _error.Foreground = Brush("Danger");
    }

    /// <summary>The text a result shows for its code entry (the owner's nickname in it); null shows the entry name. Copy keeps the real name.</summary>
    public Func<string, string>? EntryLabel { get; set; }

    /// <summary>The Explorer's sort, so the results list entries in the order the Explorer shows them; null sorts by name.</summary>
    public Func<ExplorerSort>? EntryOrder { get; set; }

    /// <summary>The code entry in front, for the current-entry scope.</summary>
    public Func<string?>? CurrentEntry { get; set; }

    /// <summary>The entries the Explorer selection stands for, for the selected-entries scope.</summary>
    public Func<IReadOnlyCollection<string>>? SelectedEntries { get; set; }

    /// <summary>Asked before a search runs; false stops it. The window uses it to apply the text typed in code editors first, as Save does.</summary>
    public Func<bool>? BeforeRun { get; set; }

    /// <summary>True while the program runs in low-memory mode; the search then decompiles one entry at a time.</summary>
    public Func<bool>? IsLowMemory { get; set; }

    public event Action<CodeHit>? OpenRequested;

    /// <summary>The pattern of the query changed (null when it is empty or not valid); the window marks it in the open code tabs.</summary>
    public event Action<Regex?>? PatternChanged;

    /// <summary>Lines of context, the cap on listed matches and whether typing searches (Settings, Editor).</summary>
    public void Configure(int context, int maxResults, bool live)
    {
        (_context, _maxResults, _live) = (context, maxResults, live);
        Changed(false);
    }

    public bool ReplaceMode
    {
        get => _replaceRow.IsVisible;
        set
        {
            if (_replaceRow.IsVisible == value) return;
            _replaceRow.IsVisible = value;
            _toggleMark.Text = value ? MarkText.Open : MarkText.Closed;
            _confirmRow.IsVisible = false;
            Rebuild();
            Changed(false);
        }
    }

    /// <summary>Puts a text in the query box (a selection sent from the code editor).</summary>
    public void SetQuery(string text) => _query.Text = text;

    /// <summary>Puts the cursor in the replace box and opens it (Ctrl+Shift+H).</summary>
    public void FocusReplace()
    {
        ReplaceMode = true;
        _replace.FocusSelected();
    }

    /// <summary>Puts the cursor in the query box (Ctrl+Shift+F).</summary>
    public void FocusQuery() => _query.FocusSelected();

    /// <summary>Every listed match, in the order of the list.</summary>
    public IReadOnlyList<CodeHit> Hits => [.. _list.All];

    /// <summary>The rows as shown: headings, matches and the row that asks for more.</summary>
    public IReadOnlyList<SearchRow> Rows => _rows;

    public string Status => _status.Text ?? "";

    public string Error => _error.Text ?? "";

    public IReadOnlyList<string> History => _history;

    /// <summary>The matches a replace will change: previewed matches that were not left out.</summary>
    public IReadOnlyList<CodeHit> Chosen => _list.Chosen;

    private CodeHit? SelectedHit => _results.SelectedItem is HitRow row ? row.Hit : null;

    /// <summary>Leaves a match out of the replace, as a click on its box does.</summary>
    public void Uncheck(CodeHit hit)
    {
        _list.SetIncluded(hit, false);
        RefreshGroup(hit.Entry, hits: false);
    }

    /// <summary>Folds or unfolds an entry.</summary>
    public void ToggleFold(string entry)
    {
        var fold = !_list.IsFolded(entry);
        _list.SetFolded(entry, fold);
        var index = IndexOfGroup(entry);
        if (index < 0) return;
        _rows[index] = _list.GroupOf(entry);
        var hits = _list.HitsOf(entry);
        if (fold) _rows.RemoveRange(index + 1, hits.Count);
        else _rows.InsertRange(index + 1, [.. hits.Select(h => new HitRow(h, _list.IsIncluded(h)))]);
    }

    /// <summary>Selects the next or previous match (F4, Shift+F4) and opens it.</summary>
    public void Step(int direction)
    {
        var from = _results.SelectedIndex;
        for (var i = from + direction; i >= 0 && i < _rows.Count; i += direction)
        {
            if (_rows[i] is not HitRow) continue;
            _results.SelectedIndex = i;
            _results.ScrollIntoView(i);
            OpenSelected();
            return;
        }
    }

    private static int _warmed;

    // The first scan pays for compiling the matcher and the line code: done once on a pool thread, so the first real search does not.
    private static void WarmUp()
    {
        if (Interlocked.Exchange(ref _warmed, 1) == 1) return;
        _ = Task.Run(CodeSearch.WarmUp);
    }

    public void Bind(Workspace? workspace)
    {
        WarmUp();
        StopRunning();
        _watched?.History.Changed -= _onEdited;
        _workspace = _watched = workspace;
        workspace?.History.Changed += _onEdited;
        _pending.Clear();
        _list.Reset();
        Rebuild();
        _status.Text = Loc.Current["search.enter"];
        _confirmRow.IsVisible = false;
        _synced = false;
    }

    /// <summary>The Explorer selection changed: a search over the selected entries covers other entries now.</summary>
    public void SelectionChanged()
    {
        if ((_scope.SelectedItem as ComboBoxItem)?.Tag as string == "selected") Changed(false);
    }

    /// <summary>Runs the search with the typed text and options now; a search that is running is cancelled first.</summary>
    public Task RunAsync() => RunAsync(explicitRun: true);

    /// <summary>Cancels a running search and detaches it from the panel, so it reports nothing when it unwinds.</summary>
    private void StopRunning()
    {
        _cancelRunning?.Invoke();
        _cancelRunning = null;
        (_busy, _cancel.IsVisible, _swapPending, _results.Opacity) = (false, false, false, 1);
        _flush.Stop();
        _pending.Clear();
    }

    private void Changed(bool forgetChoices)
    {
        if (forgetChoices) _list.ForgetChoices();
        _confirmRow.IsVisible = false;
        _extra = 0;
        if (_live) { _debounce.Stop(); _debounce.Start(); }
    }

    private CodeSearchOptions Options()
    {
        var scope = (_scope.SelectedItem as ComboBoxItem)?.Tag as string;
        IReadOnlyCollection<string>? entries = scope switch
        {
            "current" => CurrentEntry?.Invoke() is { } one ? [one] : [],
            "selected" => SelectedEntries?.Invoke() ?? [],
            _ => null,
        };
        return new CodeSearchOptions(_query.Text ?? "", _case.IsChecked == true, _regex.IsChecked == true, IsLowMemory?.Invoke() == true, _word.IsChecked == true, ReplaceMode ? _replace.Text ?? "" : null)
        {
            PreserveCase = ReplaceMode && _preserve.IsChecked == true,
            Context = _context,
            MaxHits = _maxResults + _extra,
            Entries = entries,
            Scope = scope switch { "objects" => CodeScope.Objects, "scripts" => CodeScope.Scripts, "rooms" => CodeScope.Rooms, _ => CodeScope.All },
            Files = _files.Text ?? "",
            Order = EntryOrder?.Invoke(),
        };
    }

    private async Task RunAsync(bool explicitRun)
    {
        _debounce.Stop();
        if (_workspace is not { } workspace) return;
        if (string.IsNullOrEmpty(_query.Text))
        {
            StopRunning();
            _list.Clear();
            Rebuild();
            (_status.Text, _error.Text) = (Loc.Current["search.enter"], "");
            PatternChanged?.Invoke(null);
            return;
        }

        var options = Options();
        try
        {
            var pattern = CodeSearch.CreateRegex(options); // built before the event so a bad pattern shows even when nobody listens
            PatternChanged?.Invoke(pattern);
        }
        catch (ArgumentException e)
        {
            // Shown at once, while typing: a half-written pattern is the usual cause.
            StopRunning();
            _list.Clear();
            Rebuild();
            (_status.Text, _error.Text) = ("", Loc.Current.Format("search.badPattern", ("reason", e.Message)));
            PatternChanged?.Invoke(null);
            return;
        }

        _error.Text = "";
        // Typing searches without applying the open editors each time (a failure would notify on every key); the first search after the focus came, and every Enter, does.
        if (explicitRun || !_synced)
        {
            _synced = true;
            if (BeforeRun?.Invoke() == false) return;
        }

        if (explicitRun) Remember();
        _cancelRunning?.Invoke();
        using var source = new CancellationTokenSource();
        Action cancel = source.Cancel;
        _cancelRunning = cancel;
        // Only the newest search may touch the panel; an older one that finishes late must not overwrite it.
        bool Current() => _cancelRunning == cancel;
        // A search that ends within a blink shows no Cancel button and no counters, so the panel does not flicker while typing.
        _busy = false;
        DispatcherTimer.RunOnce(() =>
        {
            if (!Current()) return;
            (_busy, _cancel.IsVisible) = (true, true);
            ShowProgress();
        }, BusyDelay);
        _confirmRow.IsVisible = false;
        _planned = options;
        _arrived.Clear();
        _pending.Clear();
        _progress = (0, 0);
        // The old list stays (dimmed) until the first new rows arrive, then is swapped in one step, so typing does not blank the list and drop the scroll position.
        if (_list.Count > 0 && !_applying) (_swapPending, _results.Opacity) = (true, 0.55);
        else { _list.Clear(); Rebuild(); }
        var completed = false;
        _flush.Start();
        try
        {
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                if (!Current()) return;
                _progress = p;
                ShowProgress();
            });
            var result = await CodeSearch.RunAsync(workspace, options, progress, hits =>
            {
                // A cancelled search may still deliver the entry its worker was on: those hits belong to a query that is gone.
                if (!source.IsCancellationRequested) _arrived.Enqueue(hits);
            }, source.Token);
            if (!Current() || source.IsCancellationRequested) return;
            _arrived.Clear();
            _pending.Clear();
            (_swapPending, _results.Opacity) = (false, 1);
            completed = true;
            _list.Clear();
            _list.Add(result.Hits); // already in the order of the options
            _list.Truncated = result.Truncated;
            Rebuild();
            _status.Text = (result.Hits.Count == 0 ? Loc.Current["search.noResults"] : Loc.Current.Format("search.results", ("hits", result.Hits.Count), ("entries", _list.Entries)))
                + (result.Failed > 0 ? " " + Loc.Current.Format("search.failed", ("count", result.Failed)) : "");
        }
        catch (Exception) when (!Current())
        {
            // A newer search took over (or the panel was bound elsewhere); it reports for itself, and whatever the old one hit is no longer news.
        }
        catch (Exception e) when (e is OperationCanceledException or ArgumentException or RegexMatchTimeoutException && Current())
        {
            _status.Text = e switch
            {
                OperationCanceledException => Loc.Current["search.cancelled"],
                RegexMatchTimeoutException => Loc.Current["search.timeout"],
                _ => Loc.Current.Format("search.badPattern", ("reason", e.Message)), // a pattern that does not parse
            };
        }
        catch (Exception e)
        {
            // Reached from an async void click handler: left alone it would end the program.
            Core.Settings.FailureReport.Report(e, "search");
            _status.Text = Loc.Current["search.cancelled"];
        }
        finally
        {
            if (Current())
            {
                if (_swapPending)
                {
                    (_swapPending, _results.Opacity) = (false, 1);
                    if (!completed) { _list.Clear(); Rebuild(); }
                }

                _cancelRunning = null;
                _busy = false;
                _cancel.IsVisible = false;
                _flush.Stop();
            }
        }
    }

    private void ShowProgress()
    {
        if (_busy) _status.Text = Loc.Current.Format("search.progressHits", ("done", _progress.Done), ("total", _progress.Total), ("hits", _list.Count));
    }

    /// <summary>Moves what the workers found so far into the list, a chunk of rows per tick so a big result never holds the UI thread; entries that came first show first, the final list is sorted.</summary>
    private void Flush()
    {
        while (_arrived.TryDequeue(out var hits))
            foreach (var hit in hits) _pending.Enqueue(hit);
        if (_swapPending && _pending.Count > 0)
        {
            (_swapPending, _results.Opacity) = (false, 1);
            _list.Clear();
            Rebuild();
        }

        // The chunk is added in one change, so the list lays out once per chunk and not once per row.
        var add = new List<SearchRow>();
        var created = new Dictionary<string, int>(StringComparer.Ordinal); // entry -> where its heading is in the chunk
        var grown = new HashSet<string>(StringComparer.Ordinal); // entries that already had a heading in the list
        while (add.Count < ChunkRows && _pending.TryDequeue(out var hit))
        {
            var known = _list.Entries;
            _list.Add([hit]);
            if (_list.Entries > known) { created[hit.Entry] = add.Count; add.Add(_list.GroupOf(hit.Entry)); }
            else if (!created.ContainsKey(hit.Entry)) grown.Add(hit.Entry);
            if (!_list.IsFolded(hit.Entry)) add.Add(new HitRow(hit, _list.IsIncluded(hit)));
        }

        if (add.Count == 0) return;
        foreach (var (entry, at) in created) add[at] = _list.GroupOf(entry); // the heading counts the whole chunk
        _rows.AddRange(add);
        foreach (var entry in grown)
            if (IndexOfGroup(entry) is var index and >= 0) _rows[index] = _list.GroupOf(entry);
        ShowProgress();
    }

    private void Rebuild()
    {
        var keep = _results.SelectedItem;
        var scroller = _results.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var offset = scroller?.Offset ?? default;
        _rows = new RowCollection(_list.Rows());
        _results.ItemsSource = _rows;
        _replaceAll.IsEnabled = _replaceOne.IsEnabled = _list.Count > 0 && !_applying;
        // The list is rebuilt when the sorted result arrives or an entry folds: the row the user was on stays selected and in view.
        var at = keep is null ? -1 : _rows.ToList().FindIndex(r => SameRow(r, keep));
        if (at < 0)
        {
            // No row to hold on to: the list keeps its distance from the top, as far as the new list is long.
            if (scroller is not null && offset.Y > 0) Dispatcher.UIThread.Post(() => scroller.Offset = offset, DispatcherPriority.Loaded);
            return;
        }

        _results.SelectedIndex = at;
        _results.ScrollIntoView(at);
    }

    private static bool SameRow(SearchRow a, object b) => (a, b) switch
    {
        (HitRow x, HitRow y) => x.Hit.Entry == y.Hit.Entry && x.Hit.Line == y.Hit.Line && x.Hit.Text == y.Hit.Text,
        (GroupRow x, GroupRow y) => x.Entry == y.Entry,
        _ => false,
    };

    /// <summary>The row list; adding or removing a run of rows is one change for the list box, not one per row.</summary>
    private sealed class RowCollection : ObservableCollection<SearchRow>
    {
        public RowCollection() { }

        public RowCollection(IEnumerable<SearchRow> rows) : base(rows) { }

        public void AddRange(List<SearchRow> rows) => InsertRange(Count, rows);

        public void InsertRange(int index, List<SearchRow> rows)
        {
            if (rows.Count == 0) return;
            for (var i = 0; i < rows.Count; i++) Items.Insert(index + i, rows[i]);
            Announce(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Add, rows, index));
        }

        public void RemoveRange(int index, int count)
        {
            if (count <= 0) return;
            var gone = Items.Skip(index).Take(count).ToList();
            for (var i = 0; i < count; i++) Items.RemoveAt(index);
            Announce(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Remove, gone, index));
        }

        private void Announce(System.Collections.Specialized.NotifyCollectionChangedEventArgs change)
        {
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(change);
        }
    }

    private int IndexOfGroup(string entry)
    {
        // Streamed entries arrive one after the other, so the one looked for is almost always near the end.
        for (var i = _rows.Count - 1; i >= 0; i--) if (_rows[i] is GroupRow g && g.Entry == entry) return i;
        return -1;
    }

    private void RefreshGroup(string entry, bool hits)
    {
        var index = IndexOfGroup(entry);
        if (index < 0) return;
        _rows[index] = _list.GroupOf(entry);
        if (!hits || _list.IsFolded(entry)) return;
        var list = _list.HitsOf(entry);
        for (var i = 0; i < list.Count; i++) _rows[index + 1 + i] = new HitRow(list[i], _list.IsIncluded(list[i]));
    }

    private void Remember()
    {
        var text = _query.Text;
        if (string.IsNullOrWhiteSpace(text) || _history.Count > 0 && _history[^1] == text) return;
        _history.Remove(text);
        _history.Add(text);
        if (_history.Count > HistorySize) _history.RemoveAt(0);
    }

    private void OnQueryKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                RunAsync().Forget("search");
                break;
            case Key.Escape when !string.IsNullOrEmpty(_query.Text):
                e.Handled = true;
                _query.Text = "";
                break;
            case Key.Up when _history.Count > 0:
                e.Handled = true;
                ShowHistory(Math.Min(_historyAt + 1, _history.Count - 1));
                break;
            case Key.Down when _historyAt >= 0:
                e.Handled = true;
                ShowHistory(_historyAt - 1);
                break;
            case Key.Down when _rows.Count > 0:
                e.Handled = true;
                if (_results.SelectedIndex < 0) _results.SelectedIndex = 0;
                _results.Focus();
                break;
        }
    }

    private void ShowHistory(int at)
    {
        _navigating = true;
        _historyAt = at;
        _query.Text = at < 0 ? _draft : _history[^(at + 1)];
        _query.CaretIndex = _query.Text.Length;
        _navigating = false;
    }

    private void OnResultsKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when _results.SelectedItem is GroupRow group:
                e.Handled = true;
                ToggleFold(group.Entry);
                break;
            case Key.Enter:
                e.Handled = true;
                OpenSelected();
                break;
            case Key.Left when _results.SelectedItem is GroupRow { Collapsed: false } open:
                e.Handled = true;
                ToggleFold(open.Entry);
                break;
            case Key.Right when _results.SelectedItem is GroupRow { Collapsed: true } closed:
                e.Handled = true;
                ToggleFold(closed.Entry);
                break;
            case Key.Up when _results.SelectedIndex <= 0:
                e.Handled = true;
                _query.FocusSelected();
                break;
        }
    }

    private void OpenSelected()
    {
        switch (_results.SelectedItem)
        {
            case HitRow row: OpenRequested?.Invoke(row.Hit); break;
            case GroupRow group: ToggleFold(group.Entry); break;
        }
    }

    // The checked matches as one undoable edit; entries that do not compile stay as they were and are named in the status.
    private async Task ApplyAsync(IReadOnlyList<CodeHit> hits)
    {
        // One replace at a time, and none on a list that is still filling: its lines are not all there yet.
        if (_applying || _cancelRunning is not null || _workspace is not { } workspace || _planned is not { Replacement: not null } options || hits.Count == 0 || BeforeRun?.Invoke() == false) return;
        _confirmRow.IsVisible = false;
        _applying = true;
        _replaceAll.IsEnabled = _replaceOne.IsEnabled = false;
        try
        {
            var result = await CodeReplace.ApplyAsync(workspace, options, hits);
            var left = new HashSet<string>(result.Failed.Concat(result.Stale ?? []), StringComparer.Ordinal);
            var at = _results.SelectedIndex;
            _list.Remove(hits.Where(h => !left.Contains(h.Entry)));
            Rebuild();
            if (_rows.Count > 0) _results.SelectedIndex = Math.Min(Math.Max(at, 0), _rows.Count - 1);
            _status.Text = Loc.Current.Format("search.replaced", ("lines", result.Lines), ("entries", result.Entries))
                + (result.Failed.Count > 0 ? " " + Loc.Current.Format("search.replaceFailed", ("entries", string.Join(", ", result.Failed))) : "")
                + (result.Stale is { Count: > 0 } ? " " + Loc.Current.Format("search.replaceStale", ("entries", string.Join(", ", result.Stale))) : "");
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or RegexMatchTimeoutException)
        {
            _status.Text = Loc.Current.Format("search.badPattern", ("reason", e.Message));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Core.Settings.FailureReport.Report(e, "search-replace");
            _status.Text = Loc.Current.Format("search.badPattern", ("reason", e.Message));
        }
        finally
        {
            _applying = false;
            _replaceAll.IsEnabled = _replaceOne.IsEnabled = _list.Count > 0;
        }
    }

    /// <summary>Replaces the selected match (the first one when none is selected).</summary>
    public Task ReplaceOneAsync()
    {
        var chosen = _list.Chosen;
        var hit = SelectedHit is { Replaced: not null } selected ? selected : chosen.Count > 0 ? chosen[0] : null;
        return hit is null ? Task.CompletedTask : ApplyAsync([hit]);
    }

    /// <summary>Asks for the go-ahead to replace every checked match: the line says how many matches in how many entries and that one Undo takes them back.</summary>
    public void AskReplaceAll()
    {
        var chosen = _list.Chosen;
        if (chosen.Count == 0) return;
        _confirmText.Text = Loc.Current.Format("search.confirm", ("matches", chosen.Count), ("entries", chosen.Select(h => h.Entry).Distinct().Count()));
        _confirmRow.IsVisible = true;
    }

    /// <summary>Replaces every checked match, as one undo step.</summary>
    public Task ReplaceAllAsync() => ApplyAsync(_list.Chosen);

    private Control View(SearchRow? row) => row switch
    {
        GroupRow group => GroupView(group),
        HitRow hit => HitView(hit),
        MoreRow more => MoreView(more),
        _ => new TextBlock(),
    };

    private Grid GroupView(GroupRow group)
    {
        var chevron = new MarkText { Text = group.Collapsed ? MarkText.Closed : MarkText.Open, Classes = { "muted" }, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = new MiddleEllipsisTextBlock { FullText = EntryLabel?.Invoke(group.Entry) ?? group.Entry, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var count = new TextBlock { Text = group.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), Classes = { "muted" }, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), Background = Brushes.Transparent };
        grid.Children.Add(chevron);
        if (ReplaceMode)
        {
            var box = new CheckBox { IsChecked = group.Included == group.Count ? true : group.Included == 0 ? false : null, IsThreeState = false, MinWidth = 0 };
            Avalonia.Automation.AutomationProperties.SetName(box, name.FullText);
            box.IsCheckedChanged += (_, _) =>
            {
                _list.SetEntryIncluded(group.Entry, box.IsChecked == true);
                RefreshGroup(group.Entry, hits: true);
            };
            Grid.SetColumn(box, 1);
            grid.Children.Add(box);
        }

        Grid.SetColumn(name, 2);
        Grid.SetColumn(count, 3);
        grid.Children.Add(name);
        grid.Children.Add(count);
        grid.Tapped += (_, e) => { if (e.Source is not (CheckBox or Avalonia.Controls.Primitives.ToggleButton)) ToggleFold(group.Entry); };
        HoverCards.Attach(name, ResourceTypes.KeyOf("code", group.Entry), name.FullText ?? "", "");
        return grid;
    }

    private Grid HitView(HitRow row)
    {
        var hit = row.Hit;
        var number = new TextBlock { Text = hit.Line.ToString(System.Globalization.CultureInfo.InvariantCulture), Classes = { "muted" }, MinWidth = 36, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        var lines = new StackPanel();
        foreach (var before in hit.Before ?? []) lines.Children.Add(Dim(before));
        var text = Marked(hit);
        lines.Children.Add(text);
        foreach (var after in hit.After ?? []) lines.Children.Add(Dim(after));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(ReplaceMode ? "Auto,Auto,*" : "Auto,*") };
        if (ReplaceMode && hit.Replaced is not null)
        {
            var box = new CheckBox { IsChecked = row.Included, MinWidth = 0, VerticalAlignment = VerticalAlignment.Top };
            Avalonia.Automation.AutomationProperties.SetName(box, Loc.Current.Format("search.include", ("entry", hit.Entry), ("line", hit.Line)));
            box.IsCheckedChanged += (_, _) =>
            {
                _list.SetIncluded(hit, box.IsChecked == true);
                RefreshGroup(hit.Entry, hits: false);
            };
            grid.Children.Add(box);
        }

        Grid.SetColumn(number, ReplaceMode ? 1 : 0);
        Grid.SetColumn(lines, ReplaceMode ? 2 : 1);
        grid.Children.Add(number);
        grid.Children.Add(lines);
        Avalonia.Automation.AutomationProperties.SetName(grid, $"{hit.Entry}({hit.Line})  {hit.Text}");
        HoverCards.Attach(text, ResourceTypes.KeyOf("code", hit.Entry), $"{EntryLabel?.Invoke(hit.Entry) ?? hit.Entry}({hit.Line})", hit.Text);
        return grid;
    }

    private Button MoreView(MoreRow more)
    {
        var button = new Button { Content = Loc.Current.Format("search.more", ("count", more.Shown)), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4) };
        button.Click += (_, _) =>
        {
            _extra += _maxResults;
            RunAsync(explicitRun: false).Forget("search");
        };
        return button;
    }

    private static TextBlock Dim(string line) => new() { Text = line, Classes = { "muted" }, TextTrimming = TextTrimming.CharacterEllipsis };

    private static IBrush? Brush(string key) => Application.Current?.FindResource(key) as IBrush;

    private static SolidColorBrush? Tint(string key, double opacity) => Application.Current?.FindResource(key) is ISolidColorBrush solid ? new SolidColorBrush(solid.Color, opacity) : null;

    /// <summary>The line with each match marked; in a replace preview the old text is struck out in red and the new text follows in green.</summary>
    private TextBlock Marked(CodeHit hit)
    {
        var marks = new List<(Run Run, int Kind)>(); // 0 match, 1 removed, 2 added
        var (text, matches) = SearchSnippet.Around(hit);
        var block = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var inlines = block.Inlines ??= [];
        var at = 0;
        foreach (var m in matches)
        {
            if (m.Start < at || m.Start + m.Length > text.Length) continue;
            if (m.Start > at) inlines.Add(new Run(text[at..m.Start]));
            var found = text.Substring(m.Start, m.Length);
            if (m.Replacement is null || !ReplaceMode)
            {
                inlines.Add(Mark(new Run(found) { FontWeight = FontWeight.Bold }, 0));
            }
            else
            {
                // The text keeps the colour of its row (the selected row has dark text on a light fill): red and green are tints behind it, and the strike and underline say the same without colour.
                inlines.Add(Mark(new Run(found) { TextDecorations = TextDecorations.Strikethrough }, 1));
                if (m.Replacement.Length > 0) inlines.Add(Mark(new Run(m.Replacement) { TextDecorations = TextDecorations.Underline }, 2));
            }

            at = m.Start + m.Length;
        }

        if (at < text.Length) inlines.Add(new Run(text[at..]));

        // A selected row is the accent colour, so a yellow, red or green tint can vanish on it: there the marks lighten the fill instead, which only helps the dark text on it.
        void Paint(bool selected)
        {
            foreach (var (run, kind) in marks)
                run.Background = selected ? kind switch { 0 => Tint("Text", 0.4), 1 => Tint("Text", 0.4), _ => null } : kind switch { 0 => Tint("Warning", 0.4), 1 => Tint("Danger", 0.4), _ => Tint("Success", 0.4) };
        }

        ListBoxItem? watched = null;
        void Follow(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Paint(watched?.Classes.Contains(":selected") == true);
        block.AttachedToVisualTree += (_, _) =>
        {
            watched = block.FindAncestorOfType<ListBoxItem>();
            if (watched is null) return;
            ((System.Collections.Specialized.INotifyCollectionChanged)watched.Classes).CollectionChanged += Follow;
            Paint(watched.Classes.Contains(":selected"));
        };
        block.DetachedFromVisualTree += (_, _) =>
        {
            if (watched is not null) ((System.Collections.Specialized.INotifyCollectionChanged)watched.Classes).CollectionChanged -= Follow;
            watched = null;
        };
        Paint(false);
        return block;

        Run Mark(Run run, int kind)
        {
            marks.Add((run, kind));
            return run;
        }
    }
}
