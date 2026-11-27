using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class SpriteFromAreaTests
{
    [Fact]
    public async Task AnAreaOfAnExistingPageBecomesAFrameANewSpriteOrAnItemWithNoNewPageAndUndoTakesThemOut()
    {
        var file = Corpus.Files(Corpus.Folder).First();
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(file);
                var workspace = window.Workspaces.Current!;
                var data = workspace.Data;
                var page = data.EmbeddedTextures.First(t => t.TextureData?.Image is { Width: >= 64, Height: >= 64 });
                var pageName = page.Name!.Content!;
                var (pages, items, sprites) = (data.EmbeddedTextures.Count, data.TexturePageItems.Count, data.Sprites.Count);

                // No item covers 3 by 5 at 1, 1 on a page this size, so an item is added; a second edit of the same area reuses it.
                workspace.Edit(new SpriteFromAreaCommand(pageName, (1, 1, 3, 5), SpriteFromAreaCommand.NewSprite, "spr_area_probe"));
                var sprite = data.Sprites.Single(s => s.Name.Content == "spr_area_probe");
                var item = sprite.Textures.Single().Texture!;
                Assert.Equal((pages, items + 1, sprites + 1), (data.EmbeddedTextures.Count, data.TexturePageItems.Count, data.Sprites.Count));
                Assert.Same(page, item.TexturePage);
                Assert.Equal((1, 1, 3, 5, 3u, 5u), (item.SourceX, item.SourceY, item.SourceWidth, item.SourceHeight, sprite.Width, sprite.Height));

                workspace.Edit(new SpriteFromAreaCommand(pageName, (1, 1, 3, 5), SpriteFromAreaCommand.AddFrame, "spr_area_probe"));
                Assert.Equal(2, sprite.Textures.Count);
                Assert.Same(item, sprite.Textures[1].Texture);
                Assert.Equal(items + 1, data.TexturePageItems.Count);

                // An area that overlaps the frame without matching it shares its pixels: painting either one must not write them in place.
                workspace.Edit(new SpriteFromAreaCommand(pageName, (2, 2, 4, 4), SpriteFromAreaCommand.ItemOnly));
                Assert.True(TextureFitEdit.Shared(data, item));
                workspace.History.Undo();

                // A sprite of another size refuses the area and nothing changes.
                Assert.Throws<InvalidOperationException>(() => workspace.Edit(new SpriteFromAreaCommand(pageName, (0, 0, 4, 4), SpriteFromAreaCommand.AddFrame, "spr_area_probe")));
                Assert.Equal(items + 1, data.TexturePageItems.Count);
                Assert.Throws<InvalidOperationException>(() => workspace.Edit(new SpriteFromAreaCommand(pageName, (0, 0, 100000, 4), SpriteFromAreaCommand.ItemOnly)));

                workspace.History.Undo();
                workspace.History.Undo();
                Assert.Equal((pages, items, sprites), (data.EmbeddedTextures.Count, data.TexturePageItems.Count, data.Sprites.Count));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void TheCommandIsRebuiltFromItsJournalArguments()
    {
        var made = new SpriteFromAreaCommand("Texture 1", (2, 3, 4, 5), SpriteFromAreaCommand.NewSprite, "spr_x");
        var again = EditCommand.Create(made.Kind, made.Args);
        Assert.Equal(made.Args, again.Args);
    }
}
