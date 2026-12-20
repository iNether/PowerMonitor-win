// SPDX-License-Identifier: GPL-2.0-or-later
// Another Power Monitor: what one PC's local API serves, read back by another PC.

using System.Net;
using System.Text;
using System.Text.Json;
using Bluetti.Core;
using Bluetti.Core.LocalApi;
using Xunit;

namespace Bluetti.Core.Tests;

public class RemoteSourceTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.FromHours(2));

    static Reading Station() => new()
    {
        Model = "AC500", Soc = 64, AcIn = 0, DcIn = 120, AcOut = 230, DcOut = 10, GridVoltage = 0, Packs = 1,
        AcOn = true, DcOn = false, CanSwitch = new HashSet<Output> { Output.Ac, Output.Dc }, Updated = Now,
    };

    static string Status(bool remoteControl = true, bool connected = true) => ApiJson.Status(new ApiState(
        Station(), new StationInfo("AC500", "2300000000001"), "Garage", connected, connected ? null : "Bluetooth is off",
        new Eta.ToEmpty(410), Now, remoteControl));

    [Fact]
    public void TheOtherPcsStatusReadsBackAsAReading()
    {
        using var doc = JsonDocument.Parse(Status());
        var (r, station, remote) = RemoteSource.Parse(doc.RootElement);
        Assert.Equal("AC500", r.Model);
        Assert.Equal(64, r.Soc);
        Assert.Equal(120, r.DcIn);
        Assert.Equal(230, r.AcOut);
        Assert.Equal(3072, r.CapacityWhNow);
        Assert.Equal(new Eta.ToEmpty(410), r.ReportedEta);
        Assert.True(r.AcOn);
        Assert.Contains(Output.Ac, r.CanSwitch);
        Assert.True(remote);
        Assert.Equal("Garage", station.Name);
        // The serial number stays on the other PC; an id stands for it.
        Assert.StartsWith("pm-", station.Serial);
        Assert.DoesNotContain("2300000000001", Status());
        Assert.Equal("pm-" + ApiJson.DeviceId("2300000000001"), station.Serial);
    }

    [Fact]
    public void NoStationOnTheOtherPcIsAProblem()
    {
        using var doc = JsonDocument.Parse(Status(connected: false));
        var e = Assert.Throws<InvalidOperationException>(() => RemoteSource.Parse(doc.RootElement));
        Assert.Contains("Bluetooth is off", e.Message);
    }

    [Fact]
    public void HistoryReadsBackAndFillsInTheOlderPast()
    {
        var t = Now.ToUnixTimeSeconds();
        var json = ApiJson.History([new(t - 7200 + 30, 0, 200, 70), new(t - 3600 + 30, 100, 150, 68)], true, Now);
        var points = RemoteSource.ParseHistory(JsonDocument.Parse(json).RootElement);
        Assert.Equal(2, points.Count);
        Assert.Equal(200, points[0].Output);

        var h = new History();
        h.Add(t - 1800, 0, 100, 66);
        Assert.Equal(2, h.Import(points, t));
        Assert.Equal(0, h.Import(points, t)); // already there
    }

    [Fact]
    public void OlderStepsReadBackWithTheirStations()
    {
        var t = Now.ToUnixTimeSeconds();
        var start = Math.Floor((t - 30 * 86400.0) / Quarter.Seconds) * Quarter.Seconds;
        Quarter[] rows = [new(start, 120, 300, 1800, 12, 60, 58, 2), new(start + 900, 0, 90, 95, 0, Quarter.NoSoc, Quarter.NoSoc, 0)];
        StationSpan[] stations = [new(0, "AC300/2300000000009"), new(start + 900, "AC500/2300000000001")];
        var json = ApiJson.Steps("2026-11", rows, stations, true, Now);
        Assert.DoesNotContain("2300000000001", json); // no serial numbers, only the device id
        var (steps, read) = RemoteSource.ParseSteps(JsonDocument.Parse(json).RootElement);
        Assert.Equal(rows, steps);
        Assert.Equal(2, read.Count);
        Assert.Equal(0, read[0].From);
        Assert.Equal(History.StationKey("AC500/2300000000001"), History.StationKey(read[1].Id));
        Assert.StartsWith("AC500/pm-", read[1].Id);

        var months = RemoteSource.ParseStepMonths(JsonDocument.Parse(ApiJson.StepMonths([("2026-11", 2)], true, Now)).RootElement);
        Assert.Equal([("2026-11", 2)], months);

        // The PC following it takes the steps older than its own minutes, once, and knows whose they are.
        var h = new History();
        h.SetDevice("AC500/pm-" + ApiJson.DeviceId("2300000000001"));
        h.Add(t - 600, 0, 100, 66);
        Assert.Equal(2, h.ImportQuarters(steps, read, t));
        Assert.Equal(0, h.ImportQuarters(steps, read, t));
        Assert.True(h.FromOtherStation(start + 100));   // the AC300's
        Assert.False(h.FromOtherStation(start + 1000)); // the same AC500, read here over the API
        Assert.False(h.FromOtherStation(t - 600));
    }

    [Fact]
    public async Task AnEarlierVersionGivesADayAndNoSteps()
    {
        var fake = new Fake(r => r.RequestUri!.PathAndQuery switch
        {
            var q when q.Contains("minutes=1440") => Json(ApiJson.History([new(Now.ToUnixTimeSeconds() - 600, 1, 2, 3)], true, Now)),
            var q when q.Contains("history") => Json("""{"error":"bad_request"}""", HttpStatusCode.BadRequest),
            _ => Json(Status()),
        });
        await using var source = new RemoteSource(new RemoteAddress("192.168.1.20", 8765, "secret"), fake);
        await source.ConnectAsync(CancellationToken.None);
        Assert.Single(await source.HistoryAsync(CancellationToken.None));
        Assert.Contains(fake.Seen, s => s.Request.RequestUri!.Query.Contains($"minutes={LocalApiServer.MaxHistoryMinutes}"));
        Assert.Empty(await source.StepMonthsAsync(CancellationToken.None));
        Assert.True(source.IsConnected);
    }

    sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Seen { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return answer(request);
        }
    }

    static HttpResponseMessage Json(string text, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task ReadsWithTheTokenAndSwitchesOnlyWhenAllowed()
    {
        var fake = new Fake(r => r.Method == HttpMethod.Post ? Json("""{"done":true}""") : Json(Status(remoteControl: false)));
        await using var source = new RemoteSource(new RemoteAddress("192.168.1.20", 8765, "secret"), fake);
        await source.ConnectAsync(CancellationToken.None);
        Assert.Equal("Bearer secret", fake.Seen[0].Request.Headers.Authorization!.ToString());
        Assert.Equal("http://192.168.1.20:8765/api/v1/status", fake.Seen[0].Request.RequestUri!.ToString());
        Assert.NotNull(source.CannotSwitch(Output.Ac));

        var allowed = new Fake(r => r.Method == HttpMethod.Post ? Json("""{"done":true}""") : Json(Status()));
        await using var other = new RemoteSource(new RemoteAddress("192.168.1.20", 8765, "secret"), allowed);
        await other.ReadAsync(CancellationToken.None);
        Assert.Null(other.CannotSwitch(Output.Ac));
        await other.SetOutputAsync(Output.Dc, true, CancellationToken.None);
        Assert.EndsWith("/api/v1/outputs/dc", allowed.Seen[^1].Request.RequestUri!.ToString());
        Assert.Equal("""{"on":true}""", allowed.Seen[^1].Body);
    }

    [Fact]
    public async Task AWrongTokenSaysSo()
    {
        var fake = new Fake(_ => Json("""{"error":"unauthorized"}""", HttpStatusCode.Unauthorized));
        await using var source = new RemoteSource(new RemoteAddress("192.168.1.20", 8765, "wrong"), fake);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => source.ReadAsync(CancellationToken.None));
        Assert.Contains("token", e.Message);
    }
}
