using Android;
using Android.App;
using Android.Content.PM;
using Android.Media;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using G3MStudio.Core.Audio;

namespace G3MStudio;

/// <summary>The device microphone through AudioRecord. Android has one input that it routes itself (built-in, headset or Bluetooth), so the list holds only the default.</summary>
internal sealed class AndroidCaptureSource(Func<Activity?> shown) : IAudioCaptureSource
{
    internal const int AskCode = 2;
    private static TaskCompletionSource? _answer;

    private static bool Allowed => ContextCompat.CheckSelfPermission(global::Android.App.Application.Context, Manifest.Permission.RecordAudio) == Permission.Granted;

    /// <summary>Called by the activity when the user answered the microphone question.</summary>
    internal static void Answered() => _answer?.TrySetResult();

    public CaptureDevices List()
    {
        if (!Allowed && shown() is { } activity)
        {
            // Runs off the UI thread, so it can wait for the user's answer and list the microphone straight away.
            var answer = _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
            activity.RunOnUiThread(() => ActivityCompat.RequestPermissions(activity, [Manifest.Permission.RecordAudio], AskCode));
            answer.Task.Wait(TimeSpan.FromMinutes(2));
        }
        return Allowed ? new([""], "") : new([], "", CaptureFailure.AccessDenied);
    }

    public IAudioCapture Open(string device) => Allowed ? new AndroidAudioCapture() : throw new CaptureException(CaptureFailure.AccessDenied);
}

internal sealed class AndroidAudioCapture : IAudioCapture
{
    private readonly AudioRecord _record;
    private short[] _scratch = [];
    private bool _disposed;

    public AndroidAudioCapture()
    {
        var size = AudioRecord.GetMinBufferSize(IAudioCapture.SampleRate, ChannelIn.Mono, Encoding.Pcm16bit);
        if (size <= 0) throw new CaptureException(CaptureFailure.NoDevice);
        // Half a second of room, so a slow UI tick never drops samples.
        _record = new AudioRecord(AudioSource.Mic, IAudioCapture.SampleRate, ChannelIn.Mono, Encoding.Pcm16bit, Math.Max(size, IAudioCapture.SampleRate));
        if (_record.State == State.Initialized) return;
        _record.Release();
        _record.Dispose();
        throw new CaptureException(CaptureFailure.Busy);
    }

    public bool IsCapturing => !_disposed && _record.RecordingState == RecordState.Recording;

    // Another app holding the microphone makes Android throw its own exception, which the recorder would not catch.
    public void Start()
    {
        try { _record.StartRecording(); }
        catch (Java.Lang.IllegalStateException) { throw new CaptureException(CaptureFailure.Busy); }
    }

    public void Stop()
    {
        // Stop throws when recording never started.
        if (!_disposed && _record.RecordingState == RecordState.Recording) _record.Stop();
    }

    public int Read(Span<short> buffer)
    {
        if (_disposed) throw new CaptureException(CaptureFailure.Lost);
        if (_scratch.Length < buffer.Length) _scratch = new short[buffer.Length];
        var read = _record.Read(_scratch, 0, buffer.Length, 1); // 1 = AudioRecord.READ_NON_BLOCKING
        if (read < 0) throw new CaptureException(CaptureFailure.Lost);
        _scratch.AsSpan(0, read).CopyTo(buffer);
        return read;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_record.RecordingState == RecordState.Recording) _record.Stop();
        _record.Release();
        _record.Dispose();
    }
}
