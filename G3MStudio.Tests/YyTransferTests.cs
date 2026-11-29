using G3MLib.DataFile;
using G3MLib.DataFile.Interop;
using G3MStudio.Core.Workspace;
using ImageMagick;

namespace G3MStudio.Tests;

public sealed class YyTransferTests
{
    private static ImportBuild BuildAll(GameMakerData data, ImportScan scan) =>
        ResourceImport.Build(data, scan.Items.Select(i => (i, ResourceImport.DefaultAction(data, i))), ImportParts.All, scan.Emitters);

    private static void MakeSource(TempDir dir)
    {
        using (var source = TestData.Create(0, true))
        {
            TestData.AddPage(source);
            for (var i = 0; i < 2; i++)
            {
                using var frame = new MagickImage(i == 0 ? MagickColors.Red : MagickColors.Blue, 24, 16);
                frame.Write(dir.File($"hero_{i}.png"), MagickFormat.Png);
            }

            File.WriteAllText(dir.File("scr_greet.gml"), "return 42;");
            new EditHistory(source).Execute(BuildAll(source, ResourceImport.Scan(source, [dir.File("hero_0.png"), dir.File("hero_1.png"), dir.File("scr_greet.gml")])).Command!);
            TestData.Write(dir.File("a.win"), source);
        }
    }

    [Theory]
    [InlineData(YyFormat.Lts2022)]
    [InlineData(YyFormat.Lts2026)]
    public async Task ASpriteAndAScriptSurviveAnExportAndAnImportIntoAnotherFile(YyFormat format)
    {
        using var dir = new TempDir();
        MakeSource(dir);

        var userData = new UserData(dir.File("user"));
        var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(dir.File("a.win"), cancellationToken: TestContext.Current.CancellationToken);
        var folder = dir.File("yy");
        var results = await YyExport.ExportAsync(workspace, folder, [("sprites", "hero"), ("scripts", "scr_greet")], format, null, TestContext.Current.CancellationToken);
        Assert.All(results, r => Assert.Equal(G3MLib.Modding.Resources.ResultKind.Written, r.Kind));
        Assert.True(File.Exists(Path.Combine(folder, "sprites", "hero", "hero.yy")));

        using var target = TestData.Create(0, true);
        TestData.AddPage(target);
        var scan = ResourceImport.Scan(target, [folder]);
        Assert.Equal(2, scan.Items.Count(i => i.Refusal is null));
        var history = new EditHistory(target);
        history.Execute(BuildAll(target, scan).Command!);

        var sprite = target.Sprites.ByName("hero")!;
        Assert.Equal((2, 24u, 16u), (sprite.Textures.Count, sprite.Width, sprite.Height));
        Assert.Contains("return 42", CodeText.Decompile(target, "gml_GlobalScript_scr_greet"), StringComparison.Ordinal);

        history.Undo();
        Assert.Null(target.Sprites.ByName("hero"));
        Assert.Null(target.Scripts.ByName("scr_greet"));
    }

    [Fact]
    public void ARoomLayerTheLibraryCannotReadIsReportedInThePreviewAndAfterTheImport()
    {
        using var dir = new TempDir();
        var room = dir.File("rm_x");
        Directory.CreateDirectory(room);
        File.WriteAllText(Path.Combine(room, "rm_x.yy"), """
            {"resourceType":"GMRoom","name":"rm_x","roomSettings":{"Width":320,"Height":240},
             "layers":[{"resourceType":"GMRInstanceLayer","name":"Instances","instances":[]},{"resourceType":"GMRFutureLayer","name":"Mystery"}]}
            """);
        using var data = TestData.Create(0);
        var scan = ResourceImport.Scan(data, [Path.Combine(room, "rm_x.yy")]);
        var item = Assert.Single(scan.Items);
        Assert.Null(item.Refusal);
        Assert.Contains("Mystery", item.Note, StringComparison.Ordinal);

        var build = BuildAll(data, scan);
        new EditHistory(data).Execute(build.Command!);
        Assert.NotNull(data.Rooms.ByName("rm_x"));
        Assert.Equal(["Mystery"], build.Yy!.Skipped);
    }

    // One project folder of assets: a script, an object (with a Create event, optionally using a sprite) and a room with one instance of it.
    private static string Project(string root, string tag, string? spriteName = null)
    {
        var scripts = Path.Combine(root, "scripts", "scr_s");
        var objects = Path.Combine(root, "objects", "obj_a");
        var rooms = Path.Combine(root, "rooms", "rm_a");
        foreach (var d in new[] { scripts, objects, rooms }) Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(scripts, "scr_s.yy"), "{\"resourceType\":\"GMScript\",\"name\":\"scr_s\"}");
        File.WriteAllText(Path.Combine(scripts, "scr_s.gml"), $"return \"{tag}\";");
        File.WriteAllText(Path.Combine(objects, "Create_0.gml"), $"made = \"{tag}\";");
        var spriteRef = spriteName is null ? "null" : $"{{\"name\":\"{spriteName}\",\"path\":\"sprites/{spriteName}/{spriteName}.yy\"}}";
        File.WriteAllText(Path.Combine(objects, "obj_a.yy"), $$"""
            {"resourceType":"GMObject","name":"obj_a","spriteId":{{spriteRef}},"eventList":[{"collisionObjectId":null,"eventNum":0,"eventType":0,"isDnD":false,"name":"","resourceType":"GMEvent"}]}
            """);
        var (x, width) = tag == "one" ? (10, 320) : (99, 640);
        File.WriteAllText(Path.Combine(rooms, "rm_a.yy"), $$$"""
            {"resourceType":"GMRoom","name":"rm_a","roomSettings":{"Width":{{{width}}},"Height":240},
             "layers":[{"resourceType":"GMRInstanceLayer","name":"Inst_{{{tag}}}","depth":0,"visible":true,"instances":[
              {"resourceType":"GMRInstance","name":"inst_1","objectId":{"name":"obj_a","path":"objects/obj_a/obj_a.yy"},"x":{{{x}}}.0,"y":5.0,"scaleX":1.0,"scaleY":1.0,"rotation":0.0,"colour":4294967295}]}]}
            """);
        return root;
    }

    private static string WithPicture(string root, string name)
    {
        var dir = Path.Combine(root, "sprites", name);
        Directory.CreateDirectory(dir);
        using var image = new MagickImage(MagickColors.Green, 8, 8);
        image.Write(Path.Combine(dir, "f0.png"), MagickFormat.Png);
        File.WriteAllText(Path.Combine(dir, name + ".yy"), $$$"""
            {"resourceType":"GMSprite","name":"{{{name}}}","width":8,"height":8,"bbox_left":0,"bbox_right":7,"bbox_top":0,"bbox_bottom":7,"frames":[{"name":"f0","resourceType":"GMSpriteFrame"}],"sequence":{"xorigin":0,"yorigin":0}}
            """);
        return root;
    }

    private static string State(GameMakerData data)
    {
        var obj = data.GameObjects.ByName("obj_a");
        var room = data.Rooms.ByName("rm_a");
        var parts = new List<string>
        {
            CodeText.Decompile(data, "gml_GlobalScript_scr_s"),
            CodeText.Decompile(data, "gml_Object_obj_a_Create_0"),
            $"sprite={obj.Sprite?.Name.Content}",
            $"room={room.Width}x{room.Height}",
        };
        foreach (var layer in room.Layers) parts.Add($"{layer.LayerName.Content}:{(layer.Data as G3MLib.DataFile.Models.GameMakerRoom.Layer.LayerInstancesData)?.Instances.Sum(i => i.X)}");
        return string.Join("|", parts);
    }

    [Fact]
    public void ReplacingAnObjectARoomAndAScriptThroughYyUndoesExactlyAndRedoes()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0, true);
        TestData.AddPage(data);
        var history = new EditHistory(data);
        history.Execute(BuildAll(data, ResourceImport.Scan(data, [Project(dir.File("one"), "one")])).Command!);
        var before = State(data);
        Assert.Contains("one", before, StringComparison.Ordinal);

        var scan = ResourceImport.Scan(data, [Project(dir.File("two"), "two")]);
        Assert.All(scan.Items, i => Assert.True(i.Exists));
        history.Execute(BuildAll(data, scan).Command!);
        var after = State(data);
        Assert.NotEqual(before, after);
        Assert.Contains("two", after, StringComparison.Ordinal);

        history.Undo();
        Assert.Equal(before, State(data));
        history.Redo();
        Assert.Equal(after, State(data));
    }

    [Fact]
    public void ASpriteAnObjectUsingItAndARoomUsingTheObjectImportInOneBatch()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0, true);
        TestData.AddPage(data);
        var root = WithPicture(Project(dir.File("p"), "one", "spr_b"), "spr_b");
        var history = new EditHistory(data);
        history.Execute(BuildAll(data, ResourceImport.Scan(data, [root])).Command!);
        Assert.Equal("spr_b", data.GameObjects.ByName("obj_a")!.Sprite?.Name.Content);
        Assert.Single(data.Rooms.ByName("rm_a")!.Layers);

        history.Undo();
        Assert.Null(data.Sprites.ByName("spr_b"));
        Assert.Null(data.GameObjects.ByName("obj_a"));
        Assert.Null(data.Rooms.ByName("rm_a"));
    }
}
