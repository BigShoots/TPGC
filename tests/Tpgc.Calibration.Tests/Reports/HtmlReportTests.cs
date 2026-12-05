using System;
using Tpgc.Calibration.Reports;
using Xunit;

namespace Tpgc.Calibration.Tests.Reports;

public class HtmlReportTests
{
    private static ReportSection Section() => new(
        "Greyscale 21 point",
        "SDR · measured 2026-12-04",
        [new ReportCard("Contrast ratio", "1984:1")],
        [new ReportImage("Luminance", [1, 2, 3])],
        [new ReportTable("Greyscale measurements", ["Patch", "ΔE"], [[new ReportCell("50%"), new ReportCell("1.20", "#4CAF50", true)]])]);

    [Fact]
    public void Writes_cards_charts_and_tables()
    {
        var html = HtmlReport.Write("Measurement report", "TPGC", new DateTime(2026, 12, 4, 10, 30, 0), [Section()]);
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("1984:1", html);
        Assert.Contains("data:image/png;base64,AQID", html);
        Assert.Contains("style=\"color:#4CAF50;font-weight:600\"", html);
        Assert.Contains("2026-12-04 10:30", html);
    }

    [Fact]
    public void Escapes_text_and_drops_unsafe_colours()
    {
        var section = new ReportSection("<script>", "", [], [],
            [new ReportTable("T", ["A"], [[new ReportCell("a & b", "red;background:url(x)", Swatch: "#12345G")]])]);
        var html = HtmlReport.Write("R", "TPGC", DateTime.Now, [section]);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("a &amp; b", html);
        Assert.DoesNotContain("url(x)", html);
        Assert.DoesNotContain("#12345G", html);
    }
}
