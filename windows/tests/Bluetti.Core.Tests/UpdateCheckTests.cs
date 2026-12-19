// SPDX-License-Identifier: GPL-2.0-or-later

using System.Net;
using System.Text;
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class UpdateCheckTests
{
    // GitHub's answer, cut down to the fields the check reads.
    const string Releases = """
        [
          {"tag_name": "win-v1.3.0", "draft": true, "prerelease": false, "html_url": "https://github.com/iNether/PowerMonitor-win/releases/tag/win-v1.3.0"},
          {"tag_name": "win-v1.2.1-ua", "draft": false, "prerelease": true},
          {"tag_name": "win-v1.2.0-ua", "draft": false, "prerelease": false},
          {"tag_name": "win-v1.1.0", "draft": false, "prerelease": false, "html_url": "https://example.com/elsewhere"},
          {"tag_name": "win-v1.0.0", "draft": false, "prerelease": false},
          {"tag_name": "v9.0.0", "draft": false, "prerelease": false},
          {"tag_name": "win-v1.10.0-beta", "draft": false, "prerelease": false}
        ]
        """;

    static UpdateInfo? Newest(string channel, string current) =>
        UpdateCheck.Newest(Encoding.UTF8.GetBytes(Releases), channel, Version.Parse(current));

    [Fact]
    public void MainBuildFindsItsOwnNewestRelease()
    {
        var found = Newest("", "1.0.0.0");
        Assert.NotNull(found);
        Assert.Equal("win-v1.1.0", found.Tag);
        Assert.Equal("1.1.0", found.Text);
        // The page comes from the tag, never from the answer's link.
        Assert.Equal("https://github.com/iNether/PowerMonitor-win/releases/tag/win-v1.1.0", found.Page.AbsoluteUri);
    }

    [Fact]
    public void OutagesBuildLooksOnlyAtUaTags()
    {
        var found = Newest("-ua", "1.0.0.0");
        Assert.NotNull(found);
        Assert.Equal("win-v1.2.0-ua", found.Tag);
        Assert.Equal("https://github.com/iNether/PowerMonitor-win/releases/tag/win-v1.2.0-ua", found.Page.AbsoluteUri);
    }

    [Fact]
    public void NothingWhenUpToDateOrNewer()
    {
        Assert.Null(Newest("", "1.1.0.0"));
        Assert.Null(Newest("", "2.0.0"));
        Assert.Null(Newest("-ua", "1.2.0.0"));
    }

    [Theory]
    [InlineData("win-v1.2.3", "", "1.2.3")]
    [InlineData("win-v1.2", "", "1.2.0")]
    [InlineData("win-v1.2.3-ua", "-ua", "1.2.3")]
    [InlineData("win-v1.2.3-ua", "", null)]
    [InlineData("win-v1.2.3", "-ua", null)]
    [InlineData("win-v1.2.3.4", "", null)]
    [InlineData("win-v1.-2.3", "", null)]
    [InlineData("win-v 1.2.3", "", null)]
    [InlineData("win-v1.2.3-beta", "", null)]
    [InlineData("v1.2.3", "", null)]
    public void ReadsVersionsFromTags(string tag, string channel, string? expected) =>
        Assert.Equal(expected, UpdateCheck.VersionOf(tag, channel) is { } v ? UpdateCheck.Show(v) : null);

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("[1, \"x\", {\"tag_name\": 5}]")]
    public void OddAnswersFindNothing(string json) =>
        Assert.Null(UpdateCheck.Newest(Encoding.UTF8.GetBytes(json), "", new Version(1, 0, 0)));

    [Fact]
    public async Task AsksGitHubWithAUserAgent()
    {
        var handler = new ReleasesHandler(Releases);
        var found = await UpdateCheck.CheckAsync("", new Version(1, 0, 0, 0), new HttpClient(handler));
        Assert.Equal("win-v1.1.0", found?.Tag);
        Assert.Equal(UpdateCheck.ReleasesApi, handler.Asked);
        Assert.Equal("PowerMonitor/1.0.0", handler.UserAgent);
    }

    [Fact]
    public async Task FailuresAreQuiet()
    {
        var logged = new List<string>();
        Assert.Null(await UpdateCheck.CheckAsync("", new Version(1, 0, 0), new HttpClient(new ReleasesHandler("", HttpStatusCode.Forbidden)), logged.Add));
        Assert.Contains(logged, l => l.Contains("403"));
        Assert.Null(await UpdateCheck.CheckAsync("", new Version(1, 0, 0), new HttpClient(new ReleasesHandler(null)), logged.Add));
    }

    sealed class ReleasesHandler(string? body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public Uri? Asked { get; private set; }
        public string? UserAgent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked = request.RequestUri;
            UserAgent = request.Headers.UserAgent.ToString();
            if (body is null) throw new HttpRequestException("No network");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
