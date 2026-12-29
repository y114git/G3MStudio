using G3MStudio.Core.Projects;

namespace G3MStudio.Tests;

public sealed class GitRemotesTests
{
    [Theory]
    [InlineData("https://host/repo.git", "https://HOST:443/repo.git/info/refs", true)]
    [InlineData("https://host:8443/repo.git", "https://host:8443/other", true)]
    [InlineData("https://host/repo.git", "https://host:8443/repo.git", false)]
    [InlineData("https://host/repo.git", "https://other/repo.git", false)]
    [InlineData("https://host/repo.git", "http://host/repo.git", false)]
    [InlineData("http://host/repo.git", "http://host/repo.git", false)]
    [InlineData("http://host/repo.git", "https://host/repo.git", false)]
    public void APasswordGoesOnlyToTheHttpsAddressOfTheRemote(string remote, string target, bool sends) =>
        Assert.Equal(sends, GitRemotes.MaySend(new Uri(remote), new Uri(target)));

    [Theory]
    [InlineData("git@github.com:owner/repo.git", true)]
    [InlineData("ssh://git@host:22/repo.git", true)]
    [InlineData("host:repo", true)]
    [InlineData("https://host:8443/repo.git", false)]
    [InlineData("git://host/repo.git", false)]
    [InlineData("/storage/emulated/0/repo", false)]
    [InlineData("C:\\repos\\remote.git", false)]
    public void OnlySshAddressesAreTurnedAway(string url, bool ssh) => Assert.Equal(ssh, GitRemotes.IsSsh(url));
}
