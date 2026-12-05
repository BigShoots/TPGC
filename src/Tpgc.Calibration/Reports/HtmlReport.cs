using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;

namespace Tpgc.Calibration.Reports;

/// <summary>A headline figure at the top of a report section, for example "Contrast ratio".</summary>
public sealed record ReportCard(string Label, string Value);

/// <summary>One table cell: its text, and optionally a text colour (#RRGGBB), bold, and a colour chip.</summary>
public readonly record struct ReportCell(string Text, string? Color = null, bool Bold = false, string? Swatch = null)
{
    public static implicit operator ReportCell(string text) => new(text);
}

public sealed record ReportTable(string Title, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<ReportCell>> Rows);

/// <summary>A chart as a PNG picture.</summary>
public sealed record ReportImage(string Title, byte[] Png, bool Wide = false);

/// <summary>One measured series in the report.</summary>
public sealed record ReportSection(string Title, string Subtitle, IReadOnlyList<ReportCard> Cards,
    IReadOnlyList<ReportImage> Images, IReadOnlyList<ReportTable> Tables);

/// <summary>
/// Writes a measurement report as one self-contained HTML file: summary figures, chart pictures
/// embedded as data URIs, and tables. It prints cleanly from a browser for a PDF.
/// </summary>
public static class HtmlReport
{
    public static string Write(string title, string source, DateTime generated, IReadOnlyList<ReportSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
        html.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        html.Append("<title>").Append(E(title)).Append("</title>\n<style>\n").Append(Css).Append("</style>\n</head>\n<body>\n");
        html.Append("<header><h1>").Append(E(title)).Append("</h1><p class=\"meta\">")
            .Append(E(source)).Append(" · ").Append(E(generated.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)))
            .Append("</p></header>\n");
        foreach (var section in sections)
        {
            html.Append("<section>\n<h2>").Append(E(section.Title)).Append("</h2>\n");
            if (section.Subtitle.Length > 0) html.Append("<p class=\"meta\">").Append(E(section.Subtitle)).Append("</p>\n");
            if (section.Cards.Count > 0)
            {
                html.Append("<div class=\"cards\">\n");
                foreach (var card in section.Cards)
                    html.Append("<div class=\"card\"><div class=\"label\">").Append(E(card.Label))
                        .Append("</div><div class=\"value\">").Append(E(card.Value)).Append("</div></div>\n");
                html.Append("</div>\n");
            }
            if (section.Images.Count > 0)
            {
                html.Append("<div class=\"charts\">\n");
                foreach (var image in section.Images)
                {
                    html.Append("<figure").Append(image.Wide ? " class=\"wide\"" : "").Append("><figcaption>").Append(E(image.Title))
                        .Append("</figcaption><img alt=\"").Append(E(image.Title)).Append("\" src=\"data:image/png;base64,")
                        .Append(Convert.ToBase64String(image.Png)).Append("\"></figure>\n");
                }
                html.Append("</div>\n");
            }
            foreach (var table in section.Tables)
            {
                html.Append("<h3>").Append(E(table.Title)).Append("</h3>\n<table>\n<thead><tr>");
                foreach (var header in table.Headers) html.Append("<th>").Append(E(header)).Append("</th>");
                html.Append("</tr></thead>\n<tbody>\n");
                foreach (var row in table.Rows)
                {
                    html.Append("<tr>");
                    foreach (var cell in row)
                    {
                        html.Append("<td");
                        var style = new List<string>();
                        if (Colour(cell.Color) is { } colour) style.Add("color:" + colour);
                        if (cell.Bold) style.Add("font-weight:600");
                        if (style.Count > 0) html.Append(" style=\"").Append(string.Join(';', style)).Append('"');
                        html.Append('>');
                        if (Colour(cell.Swatch) is { } chip) html.Append("<span class=\"chip\" style=\"background:").Append(chip).Append("\"></span>");
                        html.Append(E(cell.Text)).Append("</td>");
                    }
                    html.Append("</tr>\n");
                }
                html.Append("</tbody>\n</table>\n");
            }
            html.Append("</section>\n");
        }
        html.Append("</body>\n</html>\n");
        return html.ToString();
    }

    private static string E(string text) => WebUtility.HtmlEncode(text);

    /// <summary>Only plain #RGB or #RRGGBB colours reach the style attribute.</summary>
    private static string? Colour(string? value)
    {
        if (value is null || value.Length is not (4 or 7) || value[0] != '#') return null;
        for (var i = 1; i < value.Length; i++)
            if (!Uri.IsHexDigit(value[i])) return null;
        return value;
    }

    private const string Css = """
        :root { color-scheme: dark; }
        * { box-sizing: border-box; }
        body { margin: 0; padding: 24px 32px; background: #121314; color: #cccccc; font: 13px/1.45 "Segoe UI", system-ui, sans-serif; }
        header { border-bottom: 1px solid #2a2b2c; margin-bottom: 18px; }
        h1 { font-size: 20px; font-weight: 600; color: #e7e7e7; margin: 0 0 4px; }
        h2 { font-size: 16px; font-weight: 600; color: #e7e7e7; margin: 0 0 2px; }
        h3 { font-size: 13px; font-weight: 600; color: #e7e7e7; margin: 18px 0 6px; break-after: avoid; }
        .meta { color: #9d9d9d; margin: 0 0 12px; }
        section { background: #191a1b; border: 1px solid #2a2b2c; border-radius: 8px; padding: 16px 18px; margin-bottom: 18px; }
        .cards { display: flex; flex-wrap: wrap; gap: 10px; margin: 10px 0 14px; }
        .card { background: #202122; border: 1px solid #2a2b2c; border-radius: 6px; padding: 8px 12px; min-width: 140px; }
        .card .label { color: #9d9d9d; font-size: 11px; }
        .card .value { color: #e7e7e7; font-size: 17px; font-weight: 600; }
        .charts { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 12px; }
        figure { margin: 0; background: #121314; border: 1px solid #2a2b2c; border-radius: 6px; padding: 8px; break-inside: avoid; }
        figure.wide { grid-column: 1 / -1; }
        figcaption { color: #cccccc; font-weight: 600; font-size: 12px; margin-bottom: 4px; }
        img { width: 100%; height: auto; display: block; }
        table { border-collapse: collapse; width: 100%; font-variant-numeric: tabular-nums; }
        th { text-align: right; color: #9d9d9d; font-weight: 600; font-size: 11px; padding: 4px 8px; border-bottom: 1px solid #2a2b2c; }
        td { text-align: right; padding: 3px 8px; border-bottom: 1px solid #1f2021; }
        tr { break-inside: avoid; }
        th:first-child, td:first-child { text-align: left; }
        .chip { display: inline-block; width: 10px; height: 10px; border-radius: 2px; margin-right: 6px; vertical-align: -1px; }
        @media print { body { padding: 0; -webkit-print-color-adjust: exact; print-color-adjust: exact; } .charts { grid-template-columns: 1fr 1fr; } }
        """;
}
