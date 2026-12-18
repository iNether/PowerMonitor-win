// SPDX-License-Identifier: GPL-2.0-or-later
// The schedule card (ScheduleView.swift on the ukraine branch), the tray icon's
// verdict and the answers of the address lookups (OutageSchedule.swift).
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class OutageCardTests
{
    static DateTimeOffset Day => Outages.KyivDay(2026, 12, 5);

    static Slot[] Slots(string pattern) =>
        pattern.Select(c => c == 'X' ? Slot.Off : c == '~' ? Slot.Maybe : Slot.On).ToArray();

    // off 10:00–12:00, maybe until 12:30; off 22:00 to midnight
    static readonly string Today = new string('.', 20) + "XXXX~" + new string('.', 19) + "XXXX";
    static readonly string Tomorrow = "XX~" + new string('.', 45);

    static OutageInfo Info(DateTimeOffset now, string? today = null, string? tomorrow = null, string? emergency = null) =>
        new("Queue 1.1", "", null, null, null, emergency, today is null ? null : Slots(today),
            tomorrow is null ? null : Slots(tomorrow), Day, now);

    [Fact]
    public void RingCentreCountsDownToTheNextChange()
    {
        var c = OutageCard.Center(Info(Day.AddHours(8), Today, Tomorrow), tomorrow: false);
        Assert.Equal((RingSymbol.PowerOn, RingTint.Green, "2 h", "until the outage"), (c.Symbol, c.Tint, c.Value, c.Caption));

        // during the outage: until power is surely back (after the maybe half hour)
        c = OutageCard.Center(Info(Day.AddHours(11), Today, Tomorrow), tomorrow: false);
        Assert.Equal((RingSymbol.PowerOff, "1 h 30 min", "until power is back"), (c.Symbol, c.Value, c.Caption));

        // an outage over midnight runs on into tomorrow's slots
        c = OutageCard.Center(Info(Day.AddHours(23), Today, Tomorrow), tomorrow: false);
        Assert.Equal("2 h 30 min", c.Value);

        // without tomorrow: to the end of what is known
        c = OutageCard.Center(Info(Day.AddHours(23), Today), tomorrow: false);
        Assert.Equal(("Power off", "until the end of the schedule"), (c.Value, c.Caption));
    }

    [Fact]
    public void RingCentreForTomorrowEmergencyAndMissingDays()
    {
        Assert.Equal(("1 h 30 min", "without power tomorrow"),
            (OutageCard.Center(Info(Day.AddHours(8), Today, Tomorrow), true).Value, OutageCard.Center(Info(Day.AddHours(8), Today, Tomorrow), true).Caption));
        Assert.Equal(("No outages", "planned tomorrow"),
            (OutageCard.Center(Info(Day, Today, new string('.', 48)), true).Value, OutageCard.Center(Info(Day, Today, new string('.', 48)), true).Caption));
        var missing = OutageCard.Center(Info(Day, Today), true);
        Assert.Equal((RingSymbol.Calendar, "Tomorrow", "not published yet"), (missing.Symbol, missing.Value, missing.Caption));
        var e = OutageCard.Center(Info(Day, Today, Tomorrow, emergency: "Аварійні"), false);
        Assert.Equal((RingSymbol.Emergency, RingTint.Red, "Emergency"), (e.Symbol, e.Tint, e.Value));
    }

    [Fact]
    public void DayPeriodsSummaryAndTotals()
    {
        var periods = OutageCard.DayPeriods(Slots(Today), Day);
        Assert.Equal(2, periods.Count);
        Assert.Equal("10:00–12:00", OutageCard.PeriodText(periods[0], Day));
        Assert.Equal("back by 12:30", OutageCard.BackBy(periods[0], Day));
        Assert.Equal("22:00–24:00", OutageCard.PeriodText(periods[1], Day));
        Assert.Null(OutageCard.BackBy(periods[1], Day));

        Assert.Equal("Off 4 h, up to 4 h 30 min", OutageCard.Summary(Slots(Today), false));
        Assert.Equal("No outages planned", OutageCard.Summary(Slots(new string('.', 48)), false));
        Assert.Equal("Tomorrow's schedule is not published yet", OutageCard.Summary(null, true));
        Assert.Equal("off 4 h–4 h 30 min", OutageCard.StripTotal(Slots(Today)));
        Assert.Equal("off 1 h–1 h 30 min", OutageCard.StripTotal(Slots(Tomorrow)));
        Assert.Equal("no outages", OutageCard.StripTotal(Slots(new string('.', 48))));
    }

    [Fact]
    public void RunsSplitAtChangesAndNow()
    {
        var runs = OutageCard.Runs(Slots(Today), 21.5);
        Assert.Equal([0, 20, 21.5, 24, 25, 44], runs.Select(r => r.From));
        Assert.Equal([true, true, false, false, false, false], runs.Select(r => r.Past));
        Assert.Equal(Slot.Off, runs[1].Slot);
        Assert.Equal(Slot.Maybe, runs[3].Slot);
        Assert.Single(OutageCard.Runs(null, null));
    }

    [Fact]
    public void TrayIconVerdictOnlyDuringOrJustBeforeAnOutage()
    {
        var now = Day.AddHours(8);
        var p = new OffPeriod(Day.AddHours(10), Day.AddHours(12), Day.AddHours(12.5));
        var next = new OutageForecast(OutagePhase.Next, p, 60, OutageVerdict.Short, 500, 50);
        Assert.Null(OutageCard.IconVerdict(next, now));
        Assert.Equal(OutageVerdict.Short, OutageCard.IconVerdict(next, Day.AddHours(9.5)));
        Assert.Equal(OutageVerdict.Tight, OutageCard.IconVerdict(next with { Phase = OutagePhase.Now, Verdict = OutageVerdict.Tight }, now));
        Assert.Null(OutageCard.IconVerdict(null, now));
    }

    [Fact]
    public void ForecastUsesTheMacGridRuleWithoutAVoltage()
    {
        var periods = new[] { new OffPeriod(Day.AddHours(10), Day.AddHours(12), Day.AddHours(12.5)) };
        var days = new[] { new DaySchedule(Day, new Dictionary<string, Slot[]> { ["1.1"] = Slots(Today) }) };
        Reading Wifi(double acIn) => new() { Soc = 60, AcIn = acIn, Model = "AC500", Packs = 1, Updated = Day.AddHours(9) };
        // grid on before the outage with no AC input (a full battery): not an outage
        var i = new OutageInput("1.1", days, periods, null, null, Wifi(0), Day.AddHours(9), Day.AddHours(9));
        Assert.Equal(OutagePhase.Next, OutageText.Forecast(i)?.Phase);
        // inside the scheduled window
        i = i with { Now = Day.AddHours(11) };
        Assert.Equal(OutagePhase.Now, OutageText.Forecast(i)?.Phase);
        // past the planned end, the grid still off since before it: the outage goes on
        i = i with { Now = Day.AddHours(13) };
        Assert.Equal(OutagePhase.Unscheduled, OutageText.Forecast(i)?.Phase);
        Assert.StartsWith("Grid still off, planned until 12:00", OutageText.Info(i).Text);
    }

    // MARK: Address lookups

    [Fact]
    public void RanksExactAndWholeWordMatchesFirst()
    {
        var items = new[] { "Сороки-Львівські", "м. Львів", "Верхньодніпровськ", "м. Дніпро", "110", "10", "Мала Львівка" }
            .Select(n => new LookupItem(n, n)).ToList();
        Assert.Equal(["м. Львів", "Мала Львівка", "Сороки-Львівські"], AddressLookup.Filter(items, "львів").Select(i => i.Name));
        Assert.Equal(["м. Дніпро", "Верхньодніпровськ"], AddressLookup.Filter(items, "дніпро").Select(i => i.Name));
        Assert.Equal(["10", "110"], AddressLookup.Filter(items, "10").Select(i => i.Name));
        Assert.Equal(items.Count, AddressLookup.Filter(items, " ").Count);
    }

    [Fact]
    public void ReadsRowsAndItems()
    {
        Assert.Equal([new LookupItem("7", "Шевченка"), new LookupItem("8", "Франка")],
            AddressLookup.Items("""{"hydra:member":[{"id":7,"name":"Шевченка"},{"id":"8","name":"Франка"},{"id":9}]}""", "id", "name"));
        Assert.Single(AddressLookup.Rows("""[{"id":1}]"""));
        Assert.Empty(AddressLookup.Rows("not json"));
    }

    [Fact]
    public void ReadsTheQueueAnswers()
    {
        Assert.Equal("4.2", AddressLookup.YasnoQueue("""{"group":4,"subgroup":"2"}""").Queue);
        Assert.Equal("17.1", AddressLookup.YasnoQueue("""{"group":"17"}""").Queue);
        Assert.Equal("No queue for this address", AddressLookup.YasnoQueue("{}").Message);

        Assert.Equal("3.1", AddressLookup.BuildingQueue(["3.1", "3.1", "?"]).Queue);
        var mixed = AddressLookup.BuildingQueue(["3.1", "2.2", "3.1"]);
        Assert.Null(mixed.Queue);
        Assert.Equal("Different queues in this building (2.2, 3.1); most use 3.1. Check yours by personal account.", mixed.Message);
        Assert.Equal("No queue for this building", AddressLookup.BuildingQueue([]).Message);

        Assert.Equal("5.1", AddressLookup.MykolaivQueue(
            """[{"outageType":{"name":"ГАВ"},"outage":{"name":"2"}},{"outageType":{"name":"ГПВ"},"outage":{"name":"5.1"}}]""").Queue);
        Assert.Equal("This house is not in the hourly schedule", AddressLookup.MykolaivQueue("[]").Message);

        Assert.Equal("6.2", AddressLookup.PoltavaQueue("""[{"gp_qnum_1":"6","gp_qnum_2":2}]""").Queue);
        Assert.StartsWith("This address has several connections",
            AddressLookup.PoltavaQueue("""[{"gp_qnum_1":"","fn_accident_message":"<b>Є декілька підключень</b>"}]""").Message);
        Assert.Equal("Nothing found for this address", AddressLookup.PoltavaQueue("[]").Message);

        using var doc = System.Text.Json.JsonDocument.Parse("""{"buildingNames":"1, 3 ,5А,"}""");
        Assert.Equal(["1", "3", "5А"], AddressLookup.Buildings(doc.RootElement));
    }

    [Fact]
    public void BuildsRequestsLikeTheMacApp()
    {
        Assert.Equal("https://x/api/q?a=1&b=%D0%B2%D1%83%D0%BB%20%D0%90",
            AddressLookup.Url("https://x/api/q", new Dictionary<string, string?> { ["b"] = "вул А", ["a"] = "1", ["c"] = null }));
        Assert.Equal("seldate=%7B%22date_in%22%3A%2205-12-2026%22%7D",
            AddressLookup.FormBody(new Dictionary<string, string> { ["seldate"] = """{"date_in":"05-12-2026"}""" }));
    }

    [Fact]
    public void RegionsWithAnAddressLookupMatchTheMacApp()
    {
        Assert.Equal(["kyiv", "dnipro", "dnipro-cek", "lviv", "poltava", "mykolaiv", "ternopil", "zakarpattia"],
            OutageSources.Regions.Where(r => r.Address is not null).Select(r => r.Id));
        Assert.Equal(["Street", "House"], AddressLookup.For(OutageSources.Region("kyiv")!.Address!).Steps);
        Assert.Equal(["Branch", "Town", "Street", "House"], AddressLookup.For(OutageSources.Region("poltava")!.Address!).Steps);
        Assert.True(AddressLookup.For(OutageSources.Region("ternopil")!.Address!).ListsAll(2));
        Assert.False(AddressLookup.For(OutageSources.Region("lviv")!.Address!).ListsAll(2));
    }

    [Fact]
    public void AnUnpublishedDayShowsTheHalfHourUnderTheMouse()
    {
        Assert.Equal("Not published yet 14:00–14:30", OutageCard.UnpublishedText(28));
        Assert.Equal("Not published yet 23:30–24:00", OutageCard.UnpublishedText(47));
    }

    [Fact]
    public void RangeTextCoversTheWholeStretch()
    {
        var slots = Enumerable.Repeat(Slot.On, 48).ToArray();
        for (var i = 16; i < 23; i++) slots[i] = Slot.Off;
        slots[23] = Slot.Maybe;
        Assert.Equal("Outage 08:00–11:30", OutageCard.RangeText(slots, 20));
        Assert.Equal("Maybe 11:30–12:00", OutageCard.RangeText(slots, 23));
        Assert.Equal("Power on 12:00–24:00", OutageCard.RangeText(slots, 47));
        Assert.Equal("Power on 00:00–08:00", OutageCard.RangeText(slots, 0));
    }
}
