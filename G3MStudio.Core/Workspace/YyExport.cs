using G3MLib.DataFile.Interop;
using G3MLib.DataFile;
using G3MLib.Modding.Resources;

namespace G3MStudio.Core.Workspace;

/// <summary>Writes sprites, sounds, scripts, objects and rooms as GameMaker IDE assets (.yy), one folder per asset under <c>sprites</c>, <c>sounds</c>, <c>scripts</c>, <c>objects</c> and <c>rooms</c>.</summary>
public static class YyExport
{
    /// <summary>The Explorer types that can be written as .yy assets.</summary>
    public static readonly string[] Types = ["sprites", "sounds", "scripts", "objects", "rooms"];

    /// <summary>Runs off the calling thread under the model's read lock; one result per item, a failing item does not stop the others.</summary>
    public static Task<IReadOnlyList<ItemResult>> ExportAsync(Workspace workspace, string directory, IReadOnlyList<(string Type, string Name)> items, YyFormat format, IProgress<BatchProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var results = new List<ItemResult>();
            using (workspace.Lock.Read())
            {
                var data = workspace.Data;
                var context = workspace.DecompileContext();
                for (var i = 0; i < items.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (type, name) = items[i];
                    progress?.Report(new BatchProgress(i, items.Count, name));
                    if (!CopyPackage.IsSafeName(name))
                    {
                        results.Add(new ItemResult(name, ResultKind.Failed, "The name cannot be used as a folder name."));
                        continue;
                    }

                    var folder = Path.Combine(directory, type, name);
                    try
                    {
                        switch (type)
                        {
                            case "sprites": YySprite.Write(data.Sprites.ByName(name) ?? throw Missing(name), folder, format); break;
                            case "sounds":
                                var sound = data.Sounds.ByName(name) ?? throw Missing(name);
                                YySound.Write(sound, data, folder, format);
                                // Audio kept outside the data file (a streamed file, an audio group) is not in the model, so the folder has the settings only.
                                results.Add(new ItemResult(name, sound.AudioFile is null ? ResultKind.Warning : ResultKind.Written, sound.AudioFile is null ? "The audio is kept outside the data file and is not written." : null));
                                continue;
                            case "scripts": YyScript.Write(name, data, context, folder, format); break;
                            case "objects": YyObject.Write(data.GameObjects.ByName(name) ?? throw Missing(name), data, context, folder, format); break;
                            case "rooms": YyRoom.Write(data.Rooms.ByName(name) ?? throw Missing(name), data, context, folder, format); break;
                            default: throw new ArgumentException($"'{type}' cannot be written as a .yy asset.", nameof(items));
                        }

                        results.Add(new ItemResult(name, ResultKind.Written, null));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or InvalidDataException)
                    {
                        results.Add(new ItemResult(name, ResultKind.Failed, e.Message));
                    }
                }

                progress?.Report(new BatchProgress(items.Count, items.Count, ""));
            }

            return (IReadOnlyList<ItemResult>)results;
        }, cancellationToken);

    private static InvalidOperationException Missing(string name) => new($"'{name}' was not found.");
}
