using Android.Media;
using G3MStudio.Core.Audio;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;

namespace G3MStudio;

/// <summary>
/// Streams a clip to an <see cref="AudioTrack"/> (OpenAL Soft has no Android build). A timer refills the track from a <see cref="PcmFeeder"/> with non-blocking writes,
/// so a range, a loop and a seek need no more memory than the track buffer.
/// </summary>
internal sealed class AndroidAudioOutput : IAudioOutput
{
    private readonly int _bufferMs;
    private readonly Lock _gate = new();
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "Disposed in Dispose under the lock.")]
    private readonly Timer _pump;
    private readonly Queue<(int Frames, long From)> _queued = new(); // blocks read from the feeder and not yet heard completely
    private AudioTrack? _track;
    private int _rate, _channels;
    private PcmFeeder? _feeder;
    private short[] _block = [];
    private int _pendingOffset, _pendingShorts; // the part of the block the track did not take yet
    private long _consumed; // frames of the blocks already removed from the queue
    private int _headBase; // the playback head when the track was started from the feeder
    private bool _active, _paused, _drained, _disposed;

    private AndroidAudioOutput(AudioTrack track, int rate, int channels, int bufferMs)
    {
        (_track, _rate, _channels) = (track, rate, channels);
        _bufferMs = Math.Clamp(bufferMs, AudioOptions.MinBufferMs, AudioOptions.MaxBufferMs);
        _pump = new Timer(_ => Pump(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public event Action? Ended;

    /// <summary>Opens the audio output, or returns null when the device cannot play. The device name is not used: Android routes the sound itself.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The output owns the track and releases it in Dispose.")]
    public static IAudioOutput? TryOpen(string _, int bufferMs)
    {
        bufferMs = Math.Clamp(bufferMs, AudioOptions.MinBufferMs, AudioOptions.MaxBufferMs);
        var track = Create(44100, 2, bufferMs);
        return track is null ? null : new AndroidAudioOutput(track, 44100, 2, bufferMs);
    }

    private static AudioTrack? Create(int rate, int channels, int bufferMs)
    {
        try
        {
            var mask = channels == 1 ? ChannelOut.Mono : ChannelOut.Stereo;
            var bytes = Math.Max(AudioTrack.GetMinBufferSize(rate, mask, global::Android.Media.Encoding.Pcm16bit), (int)((long)rate * bufferMs / 1000) * channels * sizeof(short));
            using var attributesBuilder = new AudioAttributes.Builder();
            attributesBuilder.SetUsage(AudioUsageKind.Media);
            attributesBuilder.SetContentType(AudioContentType.Music);
            using var attributes = attributesBuilder.Build() ?? throw new InvalidOperationException("No audio attributes.");
            using var formatBuilder = new AudioFormat.Builder();
            formatBuilder.SetEncoding(global::Android.Media.Encoding.Pcm16bit);
            formatBuilder.SetSampleRate(rate);
            formatBuilder.SetChannelMask(mask);
            using var format = formatBuilder.Build() ?? throw new InvalidOperationException("No audio format.");
            using var builder = new AudioTrack.Builder();
            builder.SetAudioAttributes(attributes);
            builder.SetAudioFormat(format);
            builder.SetBufferSizeInBytes(bytes);
            builder.SetTransferMode(AudioTrackMode.Stream);
            var track = builder.Build();
            if (track.State == AudioTrackState.Initialized) return track;
            track.Release();
            track.Dispose();
            return null;
        }
        catch (Exception e) when (e is Java.Lang.Exception or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    public bool IsActive
    {
        get { lock (_gate) return _active; }
    }

    public bool IsPlaying
    {
        get { lock (_gate) return _active && !_paused; }
    }

    public double Volume
    {
        get;
        set
        {
            field = Math.Clamp(value, 0, 1);
            lock (_gate)
            {
                if (!_disposed) _track?.SetVolume((float)field);
            }
        }
    } = 1;

    public bool Loop
    {
        get;
        set
        {
            field = value;
            lock (_gate)
            {
                if (_feeder is null) return;
                _feeder.Loop = value;
                _drained = false; // a loop switched on near the end has more to play
            }
        }
    }

    public double Position
    {
        get
        {
            lock (_gate)
            {
                if (!_active || _feeder is null) return 0;
                return HeardFrame(_feeder) / (double)_rate;
            }
        }
    }

    // The frame being heard, with the lock held.
    private long HeardFrame(PcmFeeder feeder)
    {
        var offset = Trim();
        return _queued.Count > 0 ? feeder.Wrap(_queued.Peek().From + offset) : feeder.Wrap(feeder.Next);
    }

    // Drops the blocks heard completely and returns how far into the first one the head is. The head is an unsigned 32 bit count that wraps.
    private long Trim()
    {
        if (_track is null) return 0;
        var played = (uint)(_track.PlaybackHeadPosition - _headBase) - _consumed;
        while (_queued.Count > 0 && played >= _queued.Peek().Frames)
        {
            var frames = _queued.Dequeue().Frames;
            played -= frames;
            _consumed += frames;
        }

        return played;
    }

    public bool Load(PcmAudio clip)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            Halt();
            _feeder = new PcmFeeder(clip) { Loop = Loop };
            if (_track is null || _rate != clip.SampleRate || _channels != _feeder.Channels)
            {
                Release();
                (_rate, _channels) = (clip.SampleRate, _feeder.Channels);
                _track = Create(_rate, _channels, _bufferMs);
                _track?.SetVolume((float)Volume);
            }

            _block = new short[Math.Max(1, (int)((long)_rate * _bufferMs / 4000)) * _channels]; // four blocks fill the buffer
            return _track is not null;
        }
    }

    public void Play(double start, double end)
    {
        lock (_gate)
        {
            if (_disposed || _feeder is null) return;
            if (_track is null)
            {
                // A track that failed was released: this play makes a new one.
                _track = Create(_rate, _channels, _bufferMs);
                _track?.SetVolume((float)Volume);
                if (_track is null) return;
            }

            Halt();
            _feeder.Begin(start, end);
            Start();
        }
    }

    public void SetRange(double start, double end)
    {
        lock (_gate)
        {
            if (!_active || _feeder is null) return;
            var heard = HeardFrame(_feeder);
            if (!_feeder.SetRange(start, end)) return;
            var (from, to) = _feeder.Range;
            if (heard < from || heard >= to) Reprime(from / (double)_rate); // the position is outside the range now: start the range
            else
            {
                _drained = false; // a later end has more to play
                if (QueuedOutside(from, to)) Reprime(heard / (double)_rate);
            }
        }
    }

    // Blocks already written were cut from the old range, so one that reaches past the new range would be heard before the new range applies: they are made again from the position heard.
    private bool QueuedOutside(long from, long to)
    {
        Trim();
        var first = true;
        foreach (var (frames, at) in _queued)
        {
            if (at + frames > to || (!first && at < from)) return true;
            first = false;
        }

        return false;
    }

    // Playing again from a position without a click: the track is flushed and filled from the position, as a seek does. Called with the lock held.
    private void Reprime(double seconds)
    {
        var paused = _paused;
        Halt();
        _feeder?.Seek(seconds);
        Start(paused);
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (!_active) return;
            _track?.Pause();
            _paused = true;
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (!_active || !_paused) return;
            _paused = false;
            _track?.Play();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_disposed) Halt();
        }
    }

    public void Seek(double seconds)
    {
        lock (_gate)
        {
            if (!_active || _feeder is null) return;
            var paused = _paused;
            Halt();
            _feeder.Seek(seconds);
            Start(paused);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Halt(); // changes the timer, so the timer is disposed after it
            _pump.Dispose();
            Release();
        }
    }

    private void Release()
    {
        _track?.Release();
        _track?.Dispose();
        _track = null;
    }

    // Called with the lock held.
    private void Halt()
    {
        _pump.Change(Timeout.Infinite, Timeout.Infinite);
        _active = _paused = _drained = false;
        _queued.Clear();
        _pendingOffset = _pendingShorts = 0;
        _consumed = 0;
        if (_track is null) return;
        _track.Pause(); // Stop would play out what is buffered
        _track.Flush();
        _headBase = _track.PlaybackHeadPosition;
    }

    // A paused start only fills the buffer: playing for an instant before the pause would leak a blip of the new position.
    private void Start(bool paused = false)
    {
        (_active, _paused, _drained) = (true, paused, false);
        Fill();
        if (_queued.Count == 0)
        {
            _active = _paused = false;
            return;
        }

        if (!paused) _track?.Play();
        _pump.Change(10, 10);
    }

    private void Fill()
    {
        if (_feeder is null || _track is null) return;
        while (!_drained)
        {
            if (_pendingShorts == 0)
            {
                var (frames, from) = _feeder.Read(_block, _block.Length / _channels);
                if (frames == 0)
                {
                    _drained = true;
                    break;
                }

                _queued.Enqueue((frames, from));
                (_pendingOffset, _pendingShorts) = (0, frames * _channels);
            }

            var written = _track.Write(_block, _pendingOffset, _pendingShorts, WriteMode.NonBlocking);
            if (written < 0)
            {
                Fail();
                return;
            }

            if (written == 0) break; // the buffer is full
            _pendingOffset += written;
            _pendingShorts -= written;
        }
    }

    // Called with the lock held. A dead track (headphones gone, audio server restarted) ends the sound; the next play makes a new track.
    private void Fail()
    {
        _pump.Change(Timeout.Infinite, Timeout.Infinite);
        _active = _paused = _drained = false;
        _queued.Clear();
        _pendingOffset = _pendingShorts = 0;
        try
        {
            Release();
        }
        catch (Java.Lang.Exception e)
        {
            _track = null;
            Telemetry.Log(SentryLogLevel.Warning, "audio track release failed", ("error", e.GetType().Name));
        }
    }

    private void Pump()
    {
        var ended = false;
        lock (_gate)
        {
            if (!_active || _paused || _track is null) return;
            try
            {
                Trim();
                Fill();
                if (!_active) ended = true; // the track failed
                else if (_drained && _queued.Count == 0)
                {
                    Halt();
                    ended = true;
                }
                else if (_track.PlayState != PlayState.Playing) _track.Play(); // the device ran dry before the refill
            }
            catch (Java.Lang.Exception)
            {
                // An exception on the timer thread would end the app; the sound ends instead.
                Fail();
                ended = true;
            }
        }

        if (ended) Ended?.Invoke();
    }
}
