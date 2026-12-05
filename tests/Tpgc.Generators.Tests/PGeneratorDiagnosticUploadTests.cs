using Tpgc.Core.Patterns;
using Tpgc.Generators.PGenerator;

namespace Tpgc.Generators.Tests;

public sealed class PGeneratorDiagnosticUploadTests
{
    private static async Task<PGeneratorRemoteGenerator> ConnectAsync(FakePGenerator fake)
    {
        var generator = new PGeneratorRemoteGenerator(new PGeneratorRemoteOptions
        {
            Host = "127.0.0.1",
            Port = fake.Port,
            RequestTimeout = TimeSpan.FromSeconds(5),
            RendererRestartTimeout = TimeSpan.FromSeconds(5),
            RestartPollInterval = TimeSpan.FromMilliseconds(10),
        });
        await generator.ConnectAsync();
        return generator;
    }

    private static void AnswerUploads(FakePGenerator fake) => fake.Override = request => Task.FromResult<FakeResponse?>(request.Path switch
    {
        "/api/diagnostic/upload" => new FakeResponse(200, $"{{\"status\":\"ok\",\"filename\":\"{request.Json.GetProperty("filename").GetString()}\"}}"),
        "/api/diagnostic/video-sequence" => new FakeResponse(200, "{\"status\":\"ok\"}"),
        "/api/diagnostic/images" => new FakeResponse(200, "{\"files\":[\"pluge.png\",\"ramp.png\"]}"),
        "/api/pattern" => new FakeResponse(200, "{\"status\":\"ok\"}"),
        _ => null,
    });

    [Fact]
    public async Task Files_are_sent_in_192_KiB_chunks_with_offsets()
    {
        await using var fake = new FakePGenerator();
        AnswerUploads(fake);
        await using var generator = await ConnectAsync(fake);
        var data = new byte[PGeneratorRemoteGenerator.DiagnosticChunkBytes * 2 + 10];
        new Random(4).NextBytes(data);
        var fractions = new List<double>();

        var stored = await generator.UploadDiagnosticFileAsync(DiagnosticAssetKind.Image, "My Pluge.png", data, new SyncProgress(fractions));

        Assert.Equal("My_Pluge.png", stored);
        var chunks = fake.RequestsTo("POST", "/api/diagnostic/upload").Select(r => r.Json).ToList();
        Assert.Equal(3, chunks.Count);
        Assert.Equal([0, PGeneratorRemoteGenerator.DiagnosticChunkBytes, PGeneratorRemoteGenerator.DiagnosticChunkBytes * 2], chunks.Select(c => c.GetProperty("offset").GetInt32()));
        Assert.All(chunks, c => Assert.Equal(data.Length, c.GetProperty("total_size").GetInt32()));
        Assert.Equal([false, false, true], chunks.Select(c => c.GetProperty("is_final").GetBoolean()));
        Assert.Single(chunks.Select(c => c.GetProperty("upload_id").GetString()).Distinct());
        Assert.Equal(data, chunks.SelectMany(c => Convert.FromBase64String(c.GetProperty("content").GetString()!)).ToArray());
        Assert.Equal(1.0, fractions[^1]);
    }

    [Fact]
    public async Task Video_frames_are_sent_in_order()
    {
        await using var fake = new FakePGenerator();
        AnswerUploads(fake);
        await using var generator = await ConnectAsync(fake);

        await generator.UploadVideoFramesAsync("clip.mp4", [[1, 2], [3, 4], [5]]);

        var frames = fake.RequestsTo("POST", "/api/diagnostic/video-sequence").Select(r => r.Json).ToList();
        Assert.Equal([0, 1, 2], frames.Select(f => f.GetProperty("frame_index").GetInt32()));
        Assert.All(frames, f => Assert.Equal(3, f.GetProperty("frame_total").GetInt32()));
        Assert.All(frames, f => Assert.Equal("clip.mp4", f.GetProperty("video_filename").GetString()));
    }

    [Fact]
    public async Task A_refused_chunk_reports_the_device_message()
    {
        await using var fake = new FakePGenerator();
        fake.Override = request => Task.FromResult<FakeResponse?>(request.Path == "/api/diagnostic/upload"
            ? new FakeResponse(200, "{\"status\":\"error\",\"message\":\"Diagnostic storage unavailable\"}")
            : null);
        await using var generator = await ConnectAsync(fake);

        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() =>
            generator.UploadDiagnosticFileAsync(DiagnosticAssetKind.Video, "clip.mp4", [1, 2, 3]));
        Assert.Contains("Diagnostic storage unavailable", error.Message);
    }

    [Fact]
    public async Task Stored_files_are_listed_and_shown_by_name()
    {
        await using var fake = new FakePGenerator();
        AnswerUploads(fake);
        await using var generator = await ConnectAsync(fake);

        Assert.Equal(["pluge.png", "ramp.png"], await generator.ListDiagnosticFilesAsync(DiagnosticAssetKind.Image));
        await generator.ShowDiagnosticFileAsync(DiagnosticAssetKind.Video, "clip.mp4", SignalMode.Sdr);

        var shown = fake.RequestsTo("POST", "/api/pattern")[^1].Json;
        Assert.Equal("uploaded_diag_video", shown.GetProperty("name").GetString());
        Assert.Equal("clip.mp4", shown.GetProperty("filename").GetString());
        Assert.Equal("sdr", shown.GetProperty("signal_mode").GetString());
    }

    private sealed class SyncProgress(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }
}
