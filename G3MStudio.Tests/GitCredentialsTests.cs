using G3MStudio.Core.Projects;

namespace G3MStudio.Tests;

public sealed class GitCredentialsTests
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
        Assert.Equal(sends, GitCredentials.MaySend(new Uri(remote), new Uri(target)));
}
