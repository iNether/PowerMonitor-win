// SPDX-License-Identifier: GPL-2.0-or-later
// Translated from Sources/BluettiMonitor/EcoFlowAccount.swift.
// Finds the EcoFlow user ID by signing in once. EcoFlow stations ask for a
// hash of the account's user ID on every Bluetooth connection; after this one
// request everything is local. The password is sent only here and not kept.
//
// Same request as ha-ef-ble's eflib/login.py (github.com/rabits/ha-ef-ble,
// Apache-2.0, Copyright the ha-ef-ble contributors), rewritten in C#.

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bluetti.Core.Brands;

public static class EcoFlowAccount
{
    public enum Region { Global, Europe, Americas, China }

    public static readonly IReadOnlyList<Region> Regions = [Region.Global, Region.Europe, Region.Americas, Region.China];

    public static string Name(this Region r) => r switch
    {
        Region.Europe => Loc.T("Europe"),
        Region.Americas => Loc.T("Americas"),
        Region.China => Loc.T("China (phone number)"),
        _ => Loc.T("Global"),
    };

    internal static string Host(Region r) => r switch
    {
        Region.Europe => "api-e",
        Region.Americas => "api-a",
        Region.China => "api-cn",
        _ => "api",
    };

    public static Uri Url(Region region) => new($"https://{Host(region)}.ecoflow.com/auth/login");

    /// <summary>The sign-in request's JSON body.</summary>
    public static string Body(string login, string password, Region region)
    {
        login = login.Trim();
        var body = new JsonObject
        {
            ["scene"] = "IOT_APP",
            ["appVersion"] = "1.0.0",
            ["password"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(password)),
            ["oauth"] = new JsonObject { ["bundleId"] = "com.ef.EcoFlow" },
            ["userType"] = "ECOFLOW",
        };
        if (region == Region.China) body["phone"] = login.StartsWith("+86", StringComparison.Ordinal) ? login[3..] : login;
        else body["email"] = login;
        return body.ToJsonString();
    }

    /// <summary>The user ID from the server's answer, or the reason there is none.</summary>
    public static string UserId(int status, string response)
    {
        JsonObject? json = null;
        try { json = JsonNode.Parse(response) as JsonObject; }
        catch (JsonException) { }
        if (status != 200 || json is null) throw new InvalidOperationException(Loc.T("EcoFlow sign-in failed (server error)"));
        var code = Scalar(json["code"]) ?? "";
        if (code != "0")
            throw new InvalidOperationException(Loc.F("EcoFlow sign-in failed: {0}", Scalar(json["message"]) ?? $"code {code}"));
        return Scalar(json["data"]?["user"]?["userId"])
            ?? throw new InvalidOperationException(Loc.T("EcoFlow sign-in worked but sent no user ID"));
    }

    static string? Scalar(JsonNode? node) => node is JsonValue v
        ? v.TryGetValue<string>(out var s) ? s : v.TryGetValue<long>(out var n) ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : null
        : null;

    /// <summary>Signs in once and returns the account's user ID. Nothing is kept.</summary>
    public static async Task<string> UserIdAsync(string login, string password, Region region, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        using var request = new HttpRequestMessage(HttpMethod.Post, Url(region))
        {
            Content = new StringContent(Body(login, password, region), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await http.SendAsync(request, ct);
        return UserId((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }
}
