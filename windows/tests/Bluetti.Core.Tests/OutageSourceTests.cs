// SPDX-License-Identifier: GPL-2.0-or-later
// Ported from Tests/BluettiCoreTests/OutageSourceTests.swift on the ukraine branch.
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class OutageSourceTests
{
    static DateTimeOffset Day(int d) => Outages.KyivDay(2026, 12, d);

    [Fact]
    public void Dtek()
    {
        // 05.12.2026 keyed by Kyiv midnight (1796421600) and 06.12 by UTC midnight (1796515200).
        var hours = Enumerable.Range(1, 24).Select(h => $"\"{h}\":\"yes\"").ToArray();
        hours[5] = "\"6\":\"no\"";      // 05:00–06:00 off
        hours[6] = "\"7\":\"first\"";   // 06:00–06:30 off
        hours[7] = "\"8\":\"msecond\""; // 07:30–08:00 maybe (slot 15)
        var h = "{" + string.Join(",", hours) + "}";
        var text = $$$"""
            {"fact":{"data":{"1796421600":{"GPV6.2":{{{h}}},"GPV1.1":{"1":"yes"}},"1796515200":{"GPV6.2":{{{h}}}}},"today":1796421600},
             "attention":{"text":"Увага! Через пошкодження застосовуються аварійні відключення.\nГрафіки не діють."}}
            """;
        var f = OutageSources.ParseDtekSchedule(text);
        Assert.NotNull(f);
        Assert.Equal([Day(5), Day(6)], f.Days.Select(d => d.Day));
        var q = f.Days[0].Queues["6.2"];
        Assert.False(f.Days[0].Queues.ContainsKey("1.1")); // an incomplete queue is dropped
        Assert.Equal([Slot.On, Slot.Off, Slot.Off, Slot.Off, Slot.On, Slot.On, Slot.Maybe, Slot.On], q[9..17]);
        Assert.NotNull(f.Emergency);

        Assert.Null(OutageSources.EmergencyNotice("За наказом НЕК Укренерго діють стабілізаційні відключення.\nБудь ласка, розумно споживайте електроенергію — це допоможе уникнути екстрених відключень."));
        Assert.NotNull(OutageSources.EmergencyNotice("У Києві діють екстрені відключення."));
        Assert.NotNull(OutageSources.EmergencyNotice("Графіки погодинних відключень не застосовуються."));
        // A day without data comes as an empty list.
        Assert.Empty(OutageSources.ParseDtekSchedule("""{"fact":{"data":[]}}""")!.Days);
        Assert.Null(OutageSources.ParseDtekSchedule("<html>"));
    }

    [Fact]
    public void Yasno()
    {
        const string text = """
            {"1.1":{"today":{"slots":[{"start":0,"end":60,"type":"NotPlanned"},{"start":60,"end":270,"type":"Definite"},
              {"start":270,"end":1440,"type":"NotPlanned"}],"date":"2026-12-05T00:00:00+02:00","status":"ScheduleApplies"},
              "tomorrow":{"slots":[],"date":"2026-12-06T00:00:00+02:00","status":"WaitingForSchedule"}},
             "2.1":{"today":{"slots":[],"date":"2026-12-05T00:00:00+02:00","status":"NoOutages"}}}
            """;
        var f = OutageSources.ParseYasnoSchedule(text);
        Assert.NotNull(f);
        Assert.Equal([Day(5)], f.Days.Select(d => d.Day)); // tomorrow is not published yet
        var q = f.Days[0].Queues["1.1"];
        Assert.Equal([Slot.On, Slot.On, Slot.Off, Slot.Off, Slot.Off, Slot.Off, Slot.Off, Slot.Off, Slot.Off, Slot.On], q[0..10]);
        Assert.Equal(Enumerable.Repeat(Slot.On, 48), f.Days[0].Queues["2.1"]);
        Assert.Null(f.Emergency);

        const string em = """{"1.1":{"today":{"slots":[],"date":"2026-12-05T00:00:00+02:00","status":"EmergencyShutdowns"}}}""";
        Assert.NotNull(OutageSources.ParseYasnoSchedule(em)?.Emergency);
    }

    [Fact]
    public void Mykolaiv()
    {
        const string active = """
            [{"id":212,"from":"2026-12-04T22:00:00.000000Z","to":"2026-12-05T21:59:00.000000Z","series":[
              {"time_series_id":17,"outage_queue_id":26,"type":"OFF"},{"time_series_id":18,"outage_queue_id":26,"type":"SURE_OFF"},
              {"time_series_id":19,"outage_queue_id":26,"type":"PROBABLY_OFF"}]}]
            """;
        const string queues = """[{"id":14,"name":"1.1"},{"id":26,"name":"6.1"}]""";
        var series = Enumerable.Range(1, 48).Select(i => $"{{\"id\":{i},\"start\":\"{(i - 1) / 2:00}:{(i - 1) % 2 * 30:00}:00\"}}");
        var f = OutageSources.ParseMykolaivSchedule(active, queues, "[" + string.Join(",", series) + "]");
        Assert.NotNull(f);
        Assert.Equal([Day(5)], f.Days.Select(d => d.Day));
        Assert.Equal([Slot.On, Slot.Off, Slot.Off, Slot.Maybe, Slot.On], f.Days[0].Queues["6.1"][15..20]); // 08:00–09:30
        Assert.Equal(Enumerable.Repeat(Slot.On, 48), f.Days[0].Queues["1.1"]);
    }

    [Fact]
    public void PoltavaEmergency()
    {
        const string rows = """[{"unloaddata":"05-12-2026","unloadingtypename":"ГОП","note":"з 00:00 по 23:59"},{"unloaddata":"05-12-2026","unloadingtypename":"ГАВ","note":"з 14:00","unloadingreasonname":"за розпорядженням НЕК «Укренерго»"}]""";
        Assert.Equal("ГАВ з 14:00 за розпорядженням НЕК «Укренерго»", OutageSources.ParsePoltavaEmergency(rows, Day(5)));
        Assert.Null(OutageSources.ParsePoltavaEmergency(rows, Day(6)));
    }

    [Fact]
    public void Regions()
    {
        Assert.Equal(OutageSources.Regions.Count, OutageSources.Regions.Select(r => r.Id).Distinct().Count());
        Assert.Equal(["1.1", "1.2", "2.1", "10.1"], Outages.SortQueues(["10.1", "1.2", "2.1", "1.1"]));
        Assert.NotNull(OutageSources.Region("lviv")?.Attribution);
        Assert.Null(OutageSources.Region("poltava")?.Attribution);
        Assert.NotNull(OutageSources.Region(OutageSources.DefaultRegion));
    }

    [Fact]
    public void SettingsKeepTheRegionAndQueue()
    {
        var s = new AppSettings { OutagesOn = true, OutageRegion = "kyiv", OutageQueue = "4.2" };
        var back = AppSettings.FromJson(s.ToJson())!;
        Assert.True(back.OutagesOn);
        Assert.Equal("kyiv", back.OutageRegion);
        Assert.Equal("4.2", back.OutageQueue);
        // An unknown region goes back to the default; an older file has the feature off.
        Assert.Equal(OutageSources.DefaultRegion, AppSettings.FromJson("""{"outageRegion":"atlantis"}""")!.OutageRegion);
        Assert.False(AppSettings.FromJson("{}")!.OutagesOn);
        // Fresh settings: Dnipro (DTEK) and the bars; a saved choice stays.
        Assert.Equal("dnipro", new AppSettings().OutageRegion);
        Assert.Equal("DTEK Dnipro Electric Networks (YASNO)", OutageSources.Region(OutageSources.DefaultRegion)!.OperatorName);
        Assert.Equal(ScheduleStyle.Strips, AppSettings.FromJson("{}")!.ScheduleStyle);
        Assert.Equal(ScheduleStyle.Ring, AppSettings.FromJson(new AppSettings { ScheduleStyle = ScheduleStyle.Ring }.ToJson())!.ScheduleStyle);
        Assert.Equal("poltava", AppSettings.FromJson("""{"outageRegion":"poltava"}""")!.OutageRegion);
    }

    [Fact]
    public void AddressIsKeptOnlyWhileItsSwitchIsOn()
    {
        var address = new SavedAddress("kyiv", [new("1", "Street A"), new("2", "1")]);
        var on = AppSettings.FromJson(new AppSettings { KeepOutageAddress = true, OutageAddress = address }.ToJson())!;
        Assert.Equal("Street A, 1", on.OutageAddress!.Text);
        Assert.Equal("kyiv", on.OutageAddress.Region);
        Assert.DoesNotContain("\"text\"", new AppSettings { KeepOutageAddress = true, OutageAddress = address }.ToJson());

        var off = AppSettings.FromJson(new AppSettings { KeepOutageAddress = false, OutageAddress = address }.ToJson())!;
        Assert.Null(off.OutageAddress);
        Assert.False(AppSettings.FromJson("{}")!.KeepOutageAddress);
    }
}
