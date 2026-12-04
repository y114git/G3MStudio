using System.Runtime.CompilerServices;
using G3MLib.DataFile;
using G3MLib.DataFile.References;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// The reverse reference index of one model, built once and kept until an edit can change what refers to what (about 200 to 300 ms to build on a large game).
/// <see cref="EditHistory"/> drops it after every edit except one that says it keeps references (a rename only changes the text of strings, never which object holds which)
/// or one that names the owners it changed, which are scanned again instead.
/// Callers hold the model lock: reading for <see cref="Get"/>, writing for an edit.
/// </summary>
public sealed class ReferenceCache
{
    private static readonly ConditionalWeakTable<GameMakerData, ReferenceCache> Caches = [];

    private readonly Lock _gate = new();
    private ReferenceIndex? _index;

    public static ReferenceCache Of(GameMakerData data) => Caches.GetValue(data, _ => new ReferenceCache());

    /// <summary>True when an index is ready, so <see cref="Get"/> returns at once.</summary>
    public bool IsBuilt
    {
        get
        {
            lock (_gate) return _index is not null;
        }
    }

    public ReferenceIndex Get(GameMakerData data, CancellationToken cancellationToken = default)
    {
        lock (_gate) return _index ??= ReferenceIndex.Build(data, cancellationToken);
    }

    /// <summary>Brings the index in step with an edit just applied or reverted: kept, updated for the owners it names, or dropped.</summary>
    public void Follow(EditCommand command)
    {
        if (command.KeepsReferences) return;
        if (command.ChangedOwners is { } owners) Update(owners);
        else Invalidate();
    }

    /// <summary>Rescans the owners an edit changed in place; owners added to or removed from a list are found by the index itself. No index yet: nothing to do.</summary>
    public void Update(IReadOnlyList<object> owners)
    {
        lock (_gate)
        {
            if (_index is null) return;
            try
            {
                if (!_index.TryUpdate(owners)) _index = null; // an object that is not an owner: its change is not seen, so build again
            }
            catch
            {
                _index = null; // a half updated index would answer wrong: the next reader builds a new one
                throw;
            }
        }
    }

    public void Invalidate()
    {
        lock (_gate) _index = null;
    }
}
