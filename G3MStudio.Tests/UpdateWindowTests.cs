using G3MStudio.Core.Commands;
using G3MStudio.Core.Updates;

namespace G3MStudio.Tests;

public sealed class UpdateWindowTests
{
    [Fact]
    public async Task ANewerReleaseIsOfferedAndInstalledOnlyAfterTheUserAgrees()
    {
        using var dir = new TempDir();
        var apk = "the new apk"u8.ToArray();
        using var server = new UpdaterTests.FakeFeed(apk, "99.0.0");
        using var broken = new UpdaterTests.FakeFeed(apk, "99.0.0") { ServedBytes = "not that apk"u8.ToArray() };
        var cached = Path.Combine(Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "updates")).FullName, server.Offer.AssetName);
        File.Delete(cached); // an apk of an earlier run would be taken for this download
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                var installed = false;
                window.UpdateCheck = _ => Task.FromResult<UpdateOffer?>(null);
                await window.CheckForUpdatesAsync();
                Assert.Contains(window.Notifications.Active, n => n.Text.Contains("newest version", StringComparison.Ordinal));

                window.UpdateCheck = _ => Task.FromResult<UpdateOffer?>(new UpdateOffer(new SemVer(99, 0, 0, ""), "x.zip", new Uri("https://example.invalid/x.zip"), 1, "00"));
                window.UpdateRunner = _ =>
                {
                    installed = true;
                    return Task.CompletedTask;
                };
                window.Confirmer = (_, _) => Task.FromResult(false);
                await window.CheckForUpdatesAsync();
                Assert.False(installed);

                window.Confirmer = (_, _) => Task.FromResult(true);
                await window.CheckForUpdatesAsync();
                Assert.True(installed);

                // A phone downloads the apk, checks it and hands it to Android's installer: only Android may replace an app.
                var handed = new List<byte[]>();
                window.UpdateRunner = null;
                MainWindow.PackageInstaller = path => { handed.Add(File.ReadAllBytes(path)); return true; };
                AppCommands.PretendMobile = true;
                window.UpdateCheck = _ => Task.FromResult<UpdateOffer?>(broken.Offer);
                await window.CheckForUpdatesAsync();
                Assert.Empty(handed);
                window.UpdateCheck = _ => Task.FromResult<UpdateOffer?>(server.Offer);
                await window.CheckForUpdatesAsync();
                Assert.Equal(apk, Assert.Single(handed));
            }
            finally
            {
                AppCommands.PretendMobile = false;
                MainWindow.PackageInstaller = _ => false;
                window.Close();
                File.Delete(cached);
            }
        });
    }
}
