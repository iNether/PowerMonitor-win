// SPDX-License-Identifier: GPL-2.0-or-later
// The other brands' registry, their saved station and secrets, Bluetooth UUID
// forms, and the EcoFlow one-time sign-in request (from EcoFlowAccount.swift).

using System.Text.Json.Nodes;
using Bluetti.Core;
using Bluetti.Core.Brands;
using Xunit;

namespace Bluetti.Core.Tests.Brands;

public class BrandSettingsTests
{
    [Fact]
    public void EveryOtherBrandIsRegisteredInTheMacAppsOrder()
    {
        // The Mac app's brands in its order, then the battery BMSes this port adds.
        Assert.Equal([Brand.EcoFlow, Brand.Anker, Brand.Fossibot, Brand.Allpowers, Brand.Dji, Brand.Jackery,
                      Brand.Jbd, Brand.Daly, Brand.Jk],
            Drivers.All.Select(d => d.Brand));
        Assert.All(Drivers.All, d => Assert.True(d.Brand.IsExperimental()));
        Assert.All(Drivers.All, d => Assert.NotEmpty(d.Gatt));
        Assert.Null(Drivers.For(Brand.Bluetti));
        Assert.Null(Drivers.Capacity("AC500"));
    }

    [Fact]
    public void UuidsReadAndPrintLikeCoreBluetooth()
    {
        Assert.Equal(Guid.Parse("0000ff00-0000-1000-8000-00805f9b34fb"), BleUuid.Parse("FF00"));
        Assert.Equal(Guid.Parse("0159f5da-0000-1000-8000-00805f9b34fb"), BleUuid.Parse("0159F5DA"));
        Assert.Equal("FF00", BleUuid.Text(BleUuid.Parse("ff00")));
        Assert.Equal("0159F5DA", BleUuid.Text(BleUuid.Parse("0159F5DA")));
        var full = "6E400001-B5A3-F393-E0A9-E50E24DCCA9E";
        Assert.Equal(full, BleUuid.Text(BleUuid.Parse(full)));
        Assert.All(Drivers.All.SelectMany(d => d.Gatt), l =>
        {
            BleUuid.Parse(l.Service);
            BleUuid.Parse(l.Notify);
            BleUuid.Parse(l.Write);
        });
    }

    [Fact]
    public void TheStationAndItsSecretAreSaved()
    {
        var station = new DetectedStation(Brand.EcoFlow, "River 3", "R000000000000001",
            new Dictionary<string, string> { ["encryptType"] = "7" }, SecretKind.EcoFlowUserId);
        var s = new AppSettings { BluetoothAddress = 0x112233445566, Station = station }
            .WithSecret(SecretKind.EcoFlowUserId, " 1234567890 ");
        var back = AppSettings.FromJson(s.ToJson())!;
        Assert.Equal(station, back.Station);
        Assert.Equal("1234567890", back.Secret(SecretKind.EcoFlowUserId));
        Assert.Null(back.Secret(SecretKind.DjiPairKey));
        Assert.Null(back.WithSecret(SecretKind.EcoFlowUserId, "").Secret(SecretKind.EcoFlowUserId));
        // Older settings files have neither.
        var old = AppSettings.FromJson("{\"connection\":\"Bluetooth\",\"secrets\":null}")!;
        Assert.Null(old.Station);
        Assert.Empty(old.Secrets);
    }

    [Fact]
    public void EcoFlowSignInSendsTheSameRequestAsTheMacApp()
    {
        Assert.Equal("https://api-e.ecoflow.com/auth/login", EcoFlowAccount.Url(EcoFlowAccount.Region.Europe).ToString());
        var body = JsonNode.Parse(EcoFlowAccount.Body(" user@example.com ", "pässword", EcoFlowAccount.Region.Global))!;
        Assert.Equal("user@example.com", (string?)body["email"]);
        Assert.Equal("cMOkc3N3b3Jk", (string?)body["password"]);
        Assert.Equal("IOT_APP", (string?)body["scene"]);
        Assert.Equal("1.0.0", (string?)body["appVersion"]);
        Assert.Equal("ECOFLOW", (string?)body["userType"]);
        Assert.Equal("com.ef.EcoFlow", (string?)body["oauth"]?["bundleId"]);
        Assert.Null(body["phone"]);
        var china = JsonNode.Parse(EcoFlowAccount.Body("+8613800000000", "x", EcoFlowAccount.Region.China))!;
        Assert.Equal("13800000000", (string?)china["phone"]);
        Assert.Null(china["email"]);
    }

    [Fact]
    public void EcoFlowSignInReadsTheUserIdOrTheReason()
    {
        Assert.Equal("1234567890", EcoFlowAccount.UserId(200, "{\"code\":\"0\",\"data\":{\"user\":{\"userId\":\"1234567890\"}}}"));
        Assert.Equal("42", EcoFlowAccount.UserId(200, "{\"code\":0,\"data\":{\"user\":{\"userId\":42}}}"));
        Assert.Equal("EcoFlow sign-in failed: wrong password",
            Assert.Throws<InvalidOperationException>(() => EcoFlowAccount.UserId(200, "{\"code\":\"1001\",\"message\":\"wrong password\"}")).Message);
        Assert.Equal("EcoFlow sign-in failed: code 7",
            Assert.Throws<InvalidOperationException>(() => EcoFlowAccount.UserId(200, "{\"code\":7}")).Message);
        Assert.Equal("EcoFlow sign-in failed (server error)",
            Assert.Throws<InvalidOperationException>(() => EcoFlowAccount.UserId(500, "{}")).Message);
        Assert.Equal("EcoFlow sign-in failed (server error)",
            Assert.Throws<InvalidOperationException>(() => EcoFlowAccount.UserId(200, "<html>")).Message);
        Assert.Equal("EcoFlow sign-in worked but sent no user ID",
            Assert.Throws<InvalidOperationException>(() => EcoFlowAccount.UserId(200, "{\"code\":\"0\",\"data\":{}}")).Message);
    }
}
