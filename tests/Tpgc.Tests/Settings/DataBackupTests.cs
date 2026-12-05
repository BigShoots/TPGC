using System.IO.Compression;
using Tpgc.Core.Settings;

namespace Tpgc.Tests.Settings;

public class DataBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tpgc-backup-" + Guid.NewGuid().ToString("N"));

    private string Data => Path.Combine(_root, "data");

    public DataBackupTests()
    {
        Directory.CreateDirectory(Path.Combine(Data, "lg"));
        Directory.CreateDirectory(Path.Combine(Data, "sessions"));
        File.WriteAllText(Path.Combine(Data, "settings.json"), "{\"a\":1}");
        File.WriteAllText(Path.Combine(Data, "sessions", "run1.json"), "{}");
        File.WriteAllText(Path.Combine(Data, "lg", "clients.json"), "{\"key\":\"secret\"}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Export_leaves_out_tv_keys_and_import_restores_the_rest()
    {
        var zip = Path.Combine(_root, "b" + DataBackup.Extension);
        var result = DataBackup.Export(Data, zip, "1.0");
        Assert.Equal(2, result.Files);
        using (var archive = ZipFile.OpenRead(zip))
        {
            Assert.NotNull(archive.GetEntry(DataBackup.ManifestName));
            Assert.NotNull(archive.GetEntry("data/sessions/run1.json"));
            Assert.Null(archive.GetEntry("data/lg/clients.json"));
        }
        var other = Path.Combine(_root, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "settings.json"), "{\"a\":2}");
        var imported = DataBackup.Import(zip, other);
        Assert.Equal(2, imported.Files);
        Assert.Equal("{\"a\":1}", File.ReadAllText(Path.Combine(other, "settings.json")));
        Assert.True(File.Exists(Path.Combine(other, "sessions", "run1.json")));
        // The replaced settings were kept.
        var kept = Directory.GetFiles(Path.Combine(other, "backups"), "before-import-*.zip");
        Assert.Single(kept);
        Assert.Contains("backups", imported.Message);
    }

    [Fact]
    public void Import_refuses_other_zips_and_skips_paths_outside_the_folder()
    {
        var plain = Path.Combine(_root, "plain.zip");
        using (var z = ZipFile.Open(plain, ZipArchiveMode.Create)) z.CreateEntry("x.txt");
        Assert.Throws<InvalidDataException>(() => DataBackup.Import(plain, Data));

        var evil = Path.Combine(_root, "evil.zip");
        using (var z = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry(DataBackup.ManifestName).Open())) w.Write("{\"application\":\"TPGC\",\"format\":1}");
            using (var w = new StreamWriter(z.CreateEntry("data/../escaped.txt").Open())) w.Write("x");
            using (var w = new StreamWriter(z.CreateEntry("data/lg/clients.json").Open())) w.Write("{}");
        }
        var result = DataBackup.Import(evil, Data);
        Assert.Equal(0, result.Files);
        Assert.False(File.Exists(Path.Combine(_root, "escaped.txt")));
        Assert.Equal("{\"key\":\"secret\"}", File.ReadAllText(Path.Combine(Data, "lg", "clients.json")));
    }

    [Fact]
    public void Diagnostic_bundle_holds_system_info_and_settings_only()
    {
        var zip = Path.Combine(_root, "diag.zip");
        DataBackup.DiagnosticBundle(Data, zip, "1.0");
        using var archive = ZipFile.OpenRead(zip);
        var names = archive.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("system.json", names);
        Assert.Contains("settings.json", names);
        Assert.DoesNotContain(names, n => n.Contains("clients") || n.StartsWith("sessions"));
    }
}
