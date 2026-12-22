// SPDX-License-Identifier: GPL-2.0-or-later
// EcoFlow over the internet: request signing, the device list and the readings of a few models.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bluetti.Core;
using Bluetti.Core.Brands;
using Xunit;

namespace Bluetti.Core.Tests;

public class EcoFlowCloudTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 22, 18, 0, 0, TimeSpan.FromHours(2));

    static string Hmac(string text, string key) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void SignsParametersSortedThenTheKeys()
    {
        // As in EcoFlow's documentation: the parameters sorted by name, then accessKey, nonce and timestamp.
        var sign = EcoFlowCloudSource.Sign([("sn", "MR51ZAS4PG000001"), ("params.cmdSet", "11")], "AK", "345164", "1671171709428", "SK");
        Assert.Equal(Hmac("params.cmdSet=11&sn=MR51ZAS4PG000001&accessKey=AK&nonce=345164&timestamp=1671171709428", "SK"), sign);
        Assert.Equal(Hmac("accessKey=AK&nonce=1&timestamp=2", "SK"), EcoFlowCloudSource.Sign([], "AK", "1", "2", "SK"));
        Assert.Equal("https://api-e.ecoflow.com/", EcoFlowCloudSource.BaseUrl(EcoFlowAccount.Region.Europe).ToString());
        Assert.Equal("https://api.ecoflow.com/", EcoFlowCloudSource.BaseUrl(EcoFlowAccount.Region.Global).ToString());
    }

    static JsonElement Data(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void ReadsADeltaPro3()
    {
        var r = EcoFlowCloudSource.Parse("Delta Pro 3", Data("""
            {"cmsBattSoc": 64.5, "powInSumW": 120, "powOutSumW": 380, "powGetAcIn": 0, "powGetAcOut": 350, "cmsDsgRemTime": 410, "other": "x"}
            """), Now);
        Assert.Equal(Brand.EcoFlow, r.Brand);
        Assert.Equal(64.5, r.Soc);
        Assert.Equal(0, r.AcIn);
        Assert.Equal(120, r.DcIn);
        Assert.Equal(350, r.AcOut);
        Assert.Equal(30, r.DcOut);
        Assert.Equal(new Eta.ToEmpty(410), r.ReportedEta);
        Assert.Equal(Now, r.Updated);
    }

    [Fact]
    public void ReadsADelta2WithOneTime()
    {
        var charging = EcoFlowCloudSource.Parse("Delta 2", Data("""
            {"pd.soc": 40, "pd.wattsInSum": 500, "pd.wattsOutSum": 60, "inv.inputWatts": 500, "inv.outputWatts": 0, "pd.remainTime": -95}
            """), Now);
        Assert.Equal(40, charging.Soc);
        Assert.Equal(500, charging.AcIn);
        Assert.Equal(0, charging.DcIn);
        Assert.Equal(0, charging.AcOut);
        Assert.Equal(60, charging.DcOut);
        Assert.Equal(new Eta.ToFull(95), charging.ReportedEta);

        // No AC split: all of the output counts as AC.
        var plain = EcoFlowCloudSource.Parse("River 2", Data("""{"pd.soc": 90, "pd.wattsInSum": 0, "pd.wattsOutSum": 45, "pd.remainTime": 600}"""), Now);
        Assert.Equal(45, plain.AcOut);
        Assert.Null(plain.DcOut);
        Assert.Equal(new Eta.ToEmpty(600), plain.ReportedEta);
    }

    [Fact]
    public void NoBatteryLevelNamesTheFields()
    {
        var e = Assert.Throws<InvalidOperationException>(() => EcoFlowCloudSource.Parse("PowerOcean", Data("""{"bpSoc": 50, "sysLoadPwr": 300}"""), Now));
        Assert.Contains("bpSoc, sysLoadPwr", e.Message);
    }

    sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    const string List = """
        {"code":"0","message":"Success","data":[
          {"sn":"R331ZEB4ZE000001","deviceName":"Kitchen","online":0},
          {"sn":"MR51ZAS4PG000002","deviceName":"Garage","online":1,"productName":"DELTA Pro 3"}]}
        """;

    [Fact]
    public async Task ConnectsSignedAndReadsTheFirstOnlineStation()
    {
        var fake = new Fake(r => r.RequestUri!.AbsolutePath.EndsWith("/list")
            ? Json(List)
            : Json("""{"code":"0","data":{"cmsBattSoc":70,"powInSumW":0,"powOutSumW":200}}"""));
        await using var source = new EcoFlowCloudSource(new EcoFlowCloudAccount(EcoFlowAccount.Region.Europe, "AK", "SK"), fake, () => Now);
        await source.ConnectAsync(CancellationToken.None);
        Assert.Equal(new StationInfo("Delta Pro 3", "MR51ZAS4PG000002", "Garage"), source.Station);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(70, r.Soc);

        var read = fake.Seen[1];
        Assert.Equal("https://api-e.ecoflow.com/iot-open/sign/device/quota/all?sn=MR51ZAS4PG000002", read.RequestUri!.ToString());
        string Header(string name) => read.Headers.GetValues(name).Single();
        Assert.Equal("AK", Header("accessKey"));
        Assert.Equal(Now.ToUnixTimeMilliseconds().ToString(), Header("timestamp"));
        Assert.Equal(Hmac($"sn=MR51ZAS4PG000002&accessKey=AK&nonce={Header("nonce")}&timestamp={Header("timestamp")}", "SK"), Header("sign"));
        Assert.NotNull(source.CannotSwitch(Output.Ac));
    }

    [Fact]
    public async Task SaysWhatWentWrong()
    {
        var offline = new Fake(_ => Json(List));
        await using var chosen = new EcoFlowCloudSource(new EcoFlowCloudAccount(EcoFlowAccount.Region.Global, "AK", "SK", "R331ZEB4ZE000001"), offline);
        Assert.Contains("offline", (await Assert.ThrowsAsync<InvalidOperationException>(() => chosen.ConnectAsync(CancellationToken.None))).Message);

        await using var missing = new EcoFlowCloudSource(new EcoFlowCloudAccount(EcoFlowAccount.Region.Global, "AK", "SK", "NOPE"), offline);
        Assert.Contains("NOPE", (await Assert.ThrowsAsync<InvalidOperationException>(() => missing.ConnectAsync(CancellationToken.None))).Message);

        var refused = new Fake(_ => Json("""{"code":"8521","message":"signature is wrong"}"""));
        await using var wrong = new EcoFlowCloudSource(new EcoFlowCloudAccount(EcoFlowAccount.Region.Global, "AK", "bad"), refused);
        Assert.Contains("secret key", (await Assert.ThrowsAsync<InvalidOperationException>(() => wrong.ConnectAsync(CancellationToken.None))).Message);
        Assert.False(wrong.IsConnected);
    }
}
