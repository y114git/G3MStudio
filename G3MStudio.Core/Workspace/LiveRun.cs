namespace G3MStudio.Core.Workspace;

public enum RunState { Idle, Preparing, Running, Stopping }

/// <summary>How a run ended. A stop the user asked for is not a crash, whatever the exit code.</summary>
public sealed record RunExit(RunSpec Spec, int Code, bool Stopped, IReadOnlyList<string> Tail)
{
    public bool Crashed => Code != 0 && !Stopped;
}

/// <summary>One game process at a time: start, stop with a grace time, restart, and the output into <see cref="Log"/>. Call it from the UI thread; it reports back on that thread.</summary>
public sealed class LiveRun
{
    private GameRun? _game;
    private Task _watch = Task.CompletedTask;
    private Action? _cancelHandover;

    public RunLog Log { get; } = new();

    public RunState State { get; private set; }

    /// <summary>How long a stop waits for the game to close before it kills it.</summary>
    public TimeSpan Grace { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Whether a game that ends at once with code 0 is waited for while another process of it runs (Steam relaunch). The window sets it from the settings, where the default is Wait.</summary>
    public HandoverMode Handover { get; set; } = HandoverMode.DoNotWait;

    public IProcessList Processes { get; set; } = SystemProcesses.Instance;

    public HandoverTiming Timing { get; set; } = HandoverTiming.Default;

    public event Action? StateChanged;

    /// <summary>The game ended at once with code 0; Studio looks for a process that carries on.</summary>
    public event Action<RunSpec>? HandoverWaiting;

    /// <summary>Another process of the game took over; the run stays open until it ends.</summary>
    public event Action<RunSpec>? HandedOver;

    public event Action<RunExit>? Finished;

    /// <summary>Completes when no game runs.</summary>
    public Task WaitIdleAsync() => _watch;

    /// <summary>Gets the spec ready (the caller saves the working copy there) and starts it; false when nothing ran: one is running already, or prepare gave null.</summary>
    public async Task<bool> StartAsync(Func<Task<RunSpec?>> prepare)
    {
        if (State != RunState.Idle) return false;
        Set(RunState.Preparing);
        RunSpec? spec;
        try
        {
            spec = await prepare();
        }
        catch
        {
            Set(RunState.Idle);
            throw;
        }

        if (spec is null)
        {
            Set(RunState.Idle);
            return false;
        }

        try
        {
            foreach (var note in spec.Notes ?? []) Log.Add(note, false);
            _game = GameRun.Start(spec, (text, error) => Log.Add(text, error));
        }
        catch
        {
            Set(RunState.Idle);
            throw;
        }

        var game = _game;
        Set(RunState.Running);
        _watch = WatchAsync(game, spec);
        return true;
    }

    /// <summary>Stops the game it started (graceful, then kill) and starts again.</summary>
    public async Task<bool> RestartAsync(Func<Task<RunSpec?>> prepare)
    {
        await StopAsync();
        return await StartAsync(prepare);
    }

    public async Task StopAsync()
    {
        if (_game is not { } game || State != RunState.Running) return;
        Set(RunState.Stopping);
        _cancelHandover?.Invoke(); // a wait for a relaunched game ends; only the process Studio started is ever killed
        await game.StopAsync(Grace);
        await _watch;
    }

    /// <summary>Kills the game at once, without waiting; for a window that closes.</summary>
    public void Kill()
    {
        _cancelHandover?.Invoke();
        _game?.Stop();
    }

    private async Task WatchAsync(GameRun game, RunSpec spec)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        int code;
        try
        {
            code = await game.Exited;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            code = -1; // without this the state would stay Running for good
        }

        var stopped = game.StopRequested;
        if (code == 0 && !stopped && Handover == HandoverMode.Wait) stopped = await FollowAsync(spec, System.Diagnostics.Stopwatch.GetElapsedTime(started));
        var exit = new RunExit(spec, code, stopped, game.Tail(10));
        game.Dispose();
        _game = null;
        Set(RunState.Idle);
        Finished?.Invoke(exit);
    }

    // A launcher such as Steam ends the first process at once and starts the game again; the run copy must stay until that one ends. True when a stop cut the wait short.
    private async Task<bool> FollowAsync(RunSpec spec, TimeSpan ranFor)
    {
        using var cts = new CancellationTokenSource();
        _cancelHandover = cts.Cancel;
        var exe = spec.Compat?.Exe ?? spec.Runner;
        HandoverWaiting?.Invoke(spec);
        try
        {
            if (!await RunHandover.RelaunchedAsync(Processes, exe, ranFor, Timing, cts.Token)) return false;
            HandedOver?.Invoke(spec);
            await RunHandover.WaitEndAsync(Processes, exe, Timing, cts.Token);
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        finally
        {
            _cancelHandover = null;
        }
    }

    private void Set(RunState state)
    {
        State = state;
        StateChanged?.Invoke();
    }
}

