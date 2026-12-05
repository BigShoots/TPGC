using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tpgc.App.Services;

/// <summary>
/// Prints an HTML document to PDF with a Chromium browser already on the computer (Microsoft Edge
/// or Google Chrome) run headless, so reports need no PDF library.
/// </summary>
public static class HtmlPrinter
{
    /// <summary>The browser used to print, or null when none is installed.</summary>
    public static string? Find()
    {
        string[] candidates;
        if (OperatingSystem.IsWindows())
        {
            var x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var x64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            candidates =
            [
                Path.Combine(x86, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(x64, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(x64, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(x86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
            ];
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates =
            [
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
                "/Applications/Chromium.app/Contents/MacOS/Chromium",
            ];
        }
        else
        {
            candidates = ["/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser", "/usr/bin/microsoft-edge"];
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    public static async Task PrintToPdfAsync(string html, string pdfPath, CancellationToken cancellationToken = default)
    {
        var browser = Find() ?? throw new InvalidOperationException("No Edge or Chrome browser was found to print the PDF. Save the report as HTML instead.");
        var work = Path.Combine(Path.GetTempPath(), "tpgc-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var page = Path.Combine(work, "report.html");
            await File.WriteAllTextAsync(page, html, cancellationToken);
            if (File.Exists(pdfPath)) File.Delete(pdfPath);
            var start = new ProcessStartInfo(browser)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            foreach (var argument in new[]
            {
                "--headless", "--disable-gpu", "--no-first-run", "--no-pdf-header-footer",
                "--user-data-dir=" + Path.Combine(work, "profile"),
                "--print-to-pdf=" + pdfPath,
                new Uri(page).AbsoluteUri,
            })
            {
                start.ArgumentList.Add(argument);
            }
            using var process = Process.Start(start) ?? throw new InvalidOperationException("The browser could not be started.");
            _ = process.StandardOutput.ReadToEndAsync(cancellationToken);
            _ = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw new InvalidOperationException("The browser took too long to print the report.");
            }
            if (!File.Exists(pdfPath)) throw new InvalidOperationException("The browser did not write the PDF.");
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
                // The browser may still hold its profile for a moment; the temp folder is cleaned later.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
