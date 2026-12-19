// SPDX-License-Identifier: GPL-2.0-or-later
// The update check: once at launch the app asks GitHub for this repository's
// releases and looks for a newer one of its own build (win-v1.2.3 for the main
// build, win-v1.2.3-ua for the outages build). It only tells the user and links
// the release's page; downloading and installing stay with the user.

using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Bluetti.Core;

/// <summary>A newer release of this build: its version, its tag and its page on GitHub.</summary>
public sealed record UpdateInfo(Version Version, string Tag, Uri Page)
{
    /// <summary>The version as people read it, such as 1.2.0.</summary>
    public string Text => UpdateCheck.Show(Version);
}

public static class UpdateCheck
{
    public const string Repository = "iNether/PowerMonitor-win";
    /// <summary>GitHub's list of releases, newest first; drafts are only shown to the repository's owners.</summary>
    public static readonly Uri ReleasesApi = new($"https://api.github.com/repos/{Repository}/releases?per_page=30");
    const string TagPrefix = "win-v";

    /// <summary>
    /// Asks GitHub for the releases and returns the newest one of this build that is newer
    /// than <paramref name="current"/>, or null when there is none or GitHub can't be reached.
    /// </summary>
    /// <param name="channel">The end of this build's tags: "" for the main build, "-ua" for the outages build.</param>
    public static async Task<UpdateInfo?> CheckAsync(string channel, Version current, HttpClient? http = null,
        Action<string>? log = null, CancellationToken ct = default)
    {
        var owned = http is null;
        http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApi);
            // GitHub's API turns away requests without a User-Agent.
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("PowerMonitor", Show(current)));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                log?.Invoke($"Update check: GitHub answered {(int)response.StatusCode}.");
                return null;
            }
            // A page of 30 releases is well under a megabyte; refuse anything far larger.
            if (response.Content.Headers.ContentLength is > MaxBytes)
            {
                log?.Invoke("Update check: the answer was too large.");
                return null;
            }
            var json = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (json.Length > MaxBytes) return null;
            var found = Newest(json, channel, current);
            log?.Invoke(found is null ? "Update check: this is the newest version." : $"Update check: {found.Tag} is available.");
            return found;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            if (!ct.IsCancellationRequested) log?.Invoke($"Update check: GitHub can't be reached ({e.Message}).");
            return null;
        }
        finally
        {
            if (owned) http.Dispose();
        }
    }

    const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>
    /// The newest published release of this build in GitHub's answer that is newer than
    /// <paramref name="current"/>; drafts, pre-releases and the other build's tags are skipped.
    /// </summary>
    public static UpdateInfo? Newest(ReadOnlySpan<byte> json, string channel, Version current)
    {
        current = Normal(current);
        UpdateInfo? best = null;
        try
        {
            var reader = new Utf8JsonReader(json);
            using var doc = JsonDocument.ParseValue(ref reader);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (release.ValueKind != JsonValueKind.Object) continue;
                if (Flag(release, "draft") || Flag(release, "prerelease")) continue;
                if (!release.TryGetProperty("tag_name", out var tagValue) || tagValue.ValueKind != JsonValueKind.String) continue;
                var tag = tagValue.GetString()!;
                if (VersionOf(tag, channel) is not { } version || version <= current) continue;
                if (best is null || version > best.Version) best = new(version, tag, PageOf(tag));
            }
        }
        catch (JsonException)
        {
            return null;
        }
        return best;
    }

    /// <summary>
    /// The version in a tag of this build, such as 1.2.0 in win-v1.2.0 (main) or win-v1.2.0-ua
    /// (outages); null for any other tag, the other build's included.
    /// </summary>
    public static Version? VersionOf(string tag, string channel)
    {
        if (!tag.StartsWith(TagPrefix, StringComparison.Ordinal) || !tag.EndsWith(channel, StringComparison.Ordinal)) return null;
        var number = tag[TagPrefix.Length..^channel.Length];
        var parts = number.Split('.');
        if (parts.Length is < 2 or > 3) return null;
        var values = new int[3];
        for (var i = 0; i < parts.Length; i++)
        {
            // Digits only: no signs, spaces or a -ua left over from the other build.
            if (parts[i].Length is 0 or > 6 || !parts[i].All(char.IsAsciiDigit)) return null;
            values[i] = int.Parse(parts[i], CultureInfo.InvariantCulture);
        }
        return new Version(values[0], values[1], values[2]);
    }

    /// <summary>
    /// The release's page, built from its tag rather than taken from GitHub's answer, so the
    /// link can only ever lead to this repository's releases.
    /// </summary>
    public static Uri PageOf(string tag) => new($"https://github.com/{Repository}/releases/tag/{Uri.EscapeDataString(tag)}");

    /// <summary>The version as people read it: 1.2.0, never 1.2.0.0.</summary>
    public static string Show(Version version)
    {
        var v = Normal(version);
        return $"{v.Major}.{v.Minor}.{v.Build}";
    }

    // 1.0.0.0 (the app's own) and 1.0.0 (a tag) are the same version; Version says the first is newer.
    static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    static bool Flag(JsonElement release, string name) =>
        release.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
