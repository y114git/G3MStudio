using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

/// <summary>Failures seen in the field: each test is the case that failed there.</summary>
public sealed class FieldFailureTests
{
    [Fact]
    public void RemovingAnEventKeepsCodeAnotherEventStillRuns()
    {
        using var data = TestData.Create(1, false);
        var history = new EditHistory(data);
        history.Execute(new ObjectEventCommand("obj_0", ObjectEventCommand.Add, 0, 0));
        history.Execute(new ObjectEventCommand("obj_0", ObjectEventCommand.Add, 3, 0));
        var events = data.GameObjects[0].Events;
        var shared = events[0][0].Actions[0].CodeId!;
        var own = events[3][0].Actions[0].CodeId!;
        events[3][0].Actions.Add(new GameMakerGameObject.EventAction { CodeId = shared });

        history.Execute(new ObjectEventCommand("obj_0", ObjectEventCommand.Remove, 3, 0));

        Assert.Contains(shared, data.Code);
        Assert.DoesNotContain(own, data.Code);
        Assert.NotEmpty(TestData.Bytes(data)); // a dangling code reference made the save fail
    }

    [Fact]
    public void ASpritesTypeCannotBeChangedInThePropertyGrid()
    {
        using var sprite = new GameMakerSprite();
        var rows = PropertyModel.Describe(sprite).Where(r => r.Name is "SSpriteType" or "SWFVersion" or "SpineVersion").ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.True(r.ReadOnly)); // a SWF type set by hand saved a file that could not be read back
    }

    [Fact]
    public void OnlyAFileThatStartsWithFormIsReportedWhenItCannotBeRead()
    {
        using var dir = new TempDir();
        var (json, form) = (Path.Combine(dir.Path, "settings.json"), Path.Combine(dir.Path, "data.win"));
        File.WriteAllText(json, "{ \"a\": 1 }");
        File.WriteAllBytes(form, "FORM\0\0\0\0"u8.ToArray());
        Assert.False(WorkspaceService.IsFormFile(json));
        Assert.True(WorkspaceService.IsFormFile(form));
    }
}
