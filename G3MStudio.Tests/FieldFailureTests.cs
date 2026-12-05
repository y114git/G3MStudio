using G3MLib.DataFile;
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
        File.WriteAllBytes(form, "FORM\x10\0\0\0abcd"u8.ToArray()); // says 16 bytes follow, holds 4: cut off
        Assert.False(WorkspaceService.IsFormFile(form));
    }
    [Fact]
    public void AMarginEditInThePropertyGridRebuildsTheMaskSoTheFileStillSaves()
    {
        using var data = TestData.Create(1);
        TestData.AddPage(data);
#pragma warning disable CA2000 // the sprite belongs to the data file
        SpriteTemplate.Create(data, "spr_a");
#pragma warning restore CA2000
        var history = new EditHistory(data);
        // A 2024.6+ file sizes the mask by the margins: a mask left at the old size failed the writer's check on save
        history.Execute(SetPropertyCommand.ForGrid("sprites", "spr_a", "MarginRight", "15"));
        var sprite = data.Sprites.First(s => s.Name.Content == "spr_a");
        Assert.All(sprite.CollisionMasks, m => Assert.Equal((m.Width + 7) / 8 * m.Height, m.Data.Length));
        using (var stream = new MemoryStream()) GameMakerIO.Write(stream, data);
        history.Undo();
        Assert.Equal(SpriteTemplate.Size - 1, sprite.MarginRight);
        using (var stream = new MemoryStream()) GameMakerIO.Write(stream, data);
    }

    [Fact]
    public void TheMarkOfAShaderBlobWithoutBytesIsReadOnly()
    {
        using var shader = new GameMakerShader { PSSL_VertexData = new GameMakerShader.GameMakerRawShaderData() };
        // ticking it on a blob without bytes saved a file the writer refused
        Assert.All(PropertyModel.Describe(shader).Where(r => r.Name == "IsNull"), r => Assert.True(r.ReadOnly));
    }
    [Fact]
    public void AnEmptySlotInTheSpriteListDoesNotStopANewSprite()
    {
        using var data = TestData.Create(1);
        TestData.AddPage(data);
        data.Sprites.Add(null!); // a slot whose pointer is 0 in the file
#pragma warning disable CA2000 // the sprite belongs to the data file
        SpriteTemplate.Create(data, "spr_a");
#pragma warning restore CA2000
        Assert.Contains(data.Sprites, s => s?.Name?.Content == "spr_a");
    }
}
