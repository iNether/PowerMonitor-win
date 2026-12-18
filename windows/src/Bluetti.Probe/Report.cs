// SPDX-License-Identifier: GPL-2.0-or-later
// Plain-text output of the probe, meant to be copied and sent back as a whole.

using Bluetti.Core;

namespace Bluetti.Probe;

sealed record Row(FieldSpec Field, string Raw, FieldValue? Value)
{
    public static Row Of(FieldSpec f, byte[] payload, int groupAddr, FieldValue? v)
    {
        var off = 2 * (f.Address - groupAddr);
        var raw = off >= 0 && off + 2 * f.Size <= payload.Length ? Convert.ToHexString(payload, off, 2 * f.Size) : "?";
        return new Row(f, raw, v);
    }
}

static class Report
{
    public static void Print(string title, Reading r, IEnumerable<Row> rows, string packsFrom = "set with --packs")
    {
        Console.WriteLine();
        Console.WriteLine($"--- {title}: {r.Model} at {r.Updated:HH:mm:ss} ---");
        Console.WriteLine($"  Battery        {Num(r.Soc, "%")}");
        Console.WriteLine($"  Grid in (AC)   {Num(r.AcIn, "W")}");
        Console.WriteLine($"  Solar/DC in    {Num(r.DcIn, "W")}");
        Console.WriteLine($"  AC out         {Num(r.AcOut, "W")}");
        Console.WriteLine($"  DC/USB out     {Num(r.DcOut, "W")}");
        Console.WriteLine($"  Grid voltage   {Num(r.GridVoltage, "V")}");
        Console.WriteLine($"  AC output      {Flag(r.AcOn)}");
        Console.WriteLine($"  DC output      {Flag(r.DcOn)}");
        Console.WriteLine($"  Mode/status    {r.AcMode ?? "unknown"}");
        Console.WriteLine($"  Battery size   {Num(r.CapacityWhNow, "Wh")}{(Reading.PackModels.Contains(r.Model) ? $" ({r.Packs ?? 1} pack{(r.Packs is > 1 ? "s" : "")}, {packsFrom})" : "")}");
        Console.WriteLine($"  Total          +{r.TotalIn:0} W in, -{r.TotalOut:0} W out");
        Console.WriteLine($"  Estimate       {r.Eta switch
        {
            Eta.ToFull f => $"full in {Minutes(f.Minutes)}",
            Eta.ToEmpty e => $"empty in {Minutes(e.Minutes)}",
            Eta.Charged => "charged",
            _ => "none",
        }}");
        Console.WriteLine("  Registers:");
        foreach (var row in rows) PrintRow(row);
    }

    public static void PrintRow(Row row)
    {
        var f = row.Field;
        var value = row.Value is null ? "(discarded)" : $"{row.Value}{(f.Unit is null || row.Value is not FieldValue.Number ? "" : " " + f.Unit)}";
        Console.WriteLine($"  {f.Address,5}  {f.Name,-24} {f.Content,-14} raw {row.Raw,-16} = {value}");
    }

    static string Num(double? v, string unit) => v is { } x ? $"{x:0.#} {unit}" : "unknown";

    static string Flag(bool? v) => v switch { true => "on", false => "off", null => "unknown" };

    static string Minutes(int m) => m < 60 ? $"{m} min" : $"{m / 60} h {m % 60} min";
}
