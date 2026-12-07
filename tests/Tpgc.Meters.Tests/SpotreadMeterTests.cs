using Tpgc.Core.Meters;

namespace Tpgc.Meters.Tests;

public class SpotreadMeterTests
{
    private static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(20);

    private static SpotreadOptions Options(IMeterPromptHandler? handler = null) => new()
    {
        Locator = new ArgyllLocator(Path.Combine(Path.GetTempPath(), "tpgc-no-argyll")),
        Port = 1,
        Model = "Test Colorimeter",
        PromptHandler = handler,
        CalibrationRegistry = new StartupCalibrationRegistry(),
        StartupTimeout = TimeSpan.FromSeconds(5),
        ReadTimeout = TimeSpan.FromSeconds(5),
        RefreshCalibrationSettle = TimeSpan.Zero,
        RefreshCalibrationTimeout = TimeSpan.FromMilliseconds(200),
        QuitGrace = TimeSpan.FromMilliseconds(300),
        KillGrace = TimeSpan.FromMilliseconds(200),
        PostExitDelay = TimeSpan.Zero,
    };

    private static async Task<SpotreadMeter> OpenAsync(FakeProcessHost host, SpotreadOptions? options = null, MeterSettings? settings = null)
    {
        var meter = new SpotreadMeter(options ?? Options(), host);
        await meter.OpenAsync(settings ?? new MeterSettings { DisplayType = "l" }).WaitAsync(TestLimit);
        return meter;
    }

    [Fact]
    public async Task Normal_read_returns_the_result_line()
    {
        FakeProcessHost host = FakeProcessHost.Replaying(Transcript.White + Transcript.Prompt, Transcript.Red + Transcript.Prompt);
        await using SpotreadMeter meter = await OpenAsync(host);

        Assert.True(meter.IsOpen);
        Assert.Equal(new MeterInfo("Test Colorimeter", MeterKind.Colorimeter), meter.Info);
        Assert.Equal(string.Empty, host.Last.Keys);

        Measurement white = await meter.ReadAsync().WaitAsync(TestLimit);
        Assert.Equal(95.047, white.X, 6);
        Assert.Equal(100.0, white.Y, 6);
        Assert.Equal(108.883, white.Z, 6);
        Assert.NotNull(white.Duration);

        Measurement red = await meter.ReadAsync().WaitAsync(TestLimit);
        Assert.Equal(41.24, red.X, 6);
        Assert.Equal(21.26, red.Y, 6);
        Assert.Equal("  ", host.Last.Keys);

        await meter.CloseAsync().WaitAsync(TestLimit);
        Assert.False(meter.IsOpen);
        Assert.Equal("  Q", host.Last.Keys);
        Assert.True(host.Last.HasExited);
        Assert.False(host.Last.Killed);
    }

    [Fact]
    public async Task Every_key_is_followed_by_a_newline_and_the_process_is_not_interactive()
    {
        FakeProcessHost host = FakeProcessHost.Replaying(Transcript.White + Transcript.Prompt);
        await using SpotreadMeter meter = await OpenAsync(host);
        await meter.ReadAsync().WaitAsync(TestLimit);
        await meter.CloseAsync().WaitAsync(TestLimit);

        Assert.Equal([" \n", "Q\n"], host.Last.Writes);
        ProcessStartRequest request = Assert.Single(host.Requests);
        Assert.Equal("1", request.Environment["ARGYLL_NOT_INTERACTIVE"]);
        Assert.True(request.Environment.ContainsKey("I1D3_ESCAPE"));
        Assert.False(request.Environment.ContainsKey("I1D3_DISABLE_AIO"));
        Assert.EndsWith("spotread" + ArgyllLocator.ExecutableSuffix, request.FileName);
        Assert.Equal(["-e", "-y", "l", "-c", "1", "-x"], request.Arguments);
    }

    [Fact]
    public async Task Output_arriving_in_small_pieces_with_control_codes_is_parsed()
    {
        const string result = "\r\n\x1b[1m Result is XYZ: 12.345678 23.456789 34.567891, Yxy: 23.456789 0.175432 0.333333\x1b[0m\r\n";
        var host = new FakeProcessHost(
            p => p.EmitInPieces(Transcript.Banner + Transcript.Prompt, 7),
            (p, key) =>
            {
                if (key == 'Q')
                {
                    p.Exit(0);
                }
                else
                {
                    p.EmitInPieces(result + Transcript.Prompt, 3);
                }
            });
        await using SpotreadMeter meter = await OpenAsync(host);
        var seen = new System.Text.StringBuilder();
        meter.OutputReceived += text =>
        {
            lock (seen)
            {
                seen.Append(text);
            }
        };

        Measurement reading = await meter.ReadAsync().WaitAsync(TestLimit);

        Assert.Equal(12.345678, reading.X, 9);
        Assert.Equal(23.456789, reading.Y, 9);
        Assert.Equal(34.567891, reading.Z, 9);
        lock (seen)
        {
            Assert.DoesNotContain('\x1b', seen.ToString());
            Assert.DoesNotContain('\r', seen.ToString());
        }
    }

    [Fact]
    public async Task A_result_line_is_not_read_until_it_is_complete()
    {
        var host = new FakeProcessHost(
            p => p.Emit(Transcript.Banner + Transcript.Prompt),
            (p, key) =>
            {
                if (key == 'Q')
                {
                    p.Exit(0);
                    return;
                }

                p.Emit("\n Result is XYZ: 95.0 100.0 108.8");
                _ = Task.Run(async () =>
                {
                    await Task.Delay(150);
                    p.Emit("83000, Yxy: 100.000000 0.312727 0.329023\n" + Transcript.Prompt);
                });
            });
        await using SpotreadMeter meter = await OpenAsync(host);

        Measurement reading = await meter.ReadAsync().WaitAsync(TestLimit);

        Assert.Equal(108.883, reading.Z, 6);
    }

    [Fact]
    public async Task Read_needing_dark_calibration_asks_the_operator_then_reads()
    {
        var handler = new RecordingPromptHandler();
        FakeProcessHost host = FakeProcessHost.Replaying(
            Transcript.DarkCalibration,
            Transcript.CalibrationComplete + Transcript.Prompt,
            Transcript.White + Transcript.Prompt);
        await using SpotreadMeter meter = await OpenAsync(host, Options(handler));

        Measurement reading = await meter.ReadAsync().WaitAsync(TestLimit);

        Assert.Equal(100.0, reading.Y, 6);
        Assert.Equal([MeterPromptKind.DarkCalibration, MeterPromptKind.PositionOnScreen], handler.Kinds);
        Assert.Equal("   ", host.Last.Keys);
        Assert.True(meter.IsOpen);
    }

    [Fact]
    public async Task Read_needing_calibration_fails_when_nobody_can_do_it()
    {
        FakeProcessHost host = FakeProcessHost.Replaying(Transcript.DarkCalibration);
        await using SpotreadMeter meter = await OpenAsync(host);

        var error = await Assert.ThrowsAsync<MeterCalibrationException>(() => meter.ReadAsync().WaitAsync(TestLimit));

        Assert.Equal(MeterPromptKind.DarkCalibration, error.Kind);
        Assert.False(meter.IsOpen);
    }

    [Fact]
    public async Task Spectrometer_start_up_walks_through_the_white_tile_and_later_starts_pass_N()
    {
        var handler = new RecordingPromptHandler();
        SpotreadOptions options = Options(handler) with { Kind = MeterKind.Spectrometer, UsbId = "0971:2000", Model = "i1Pro 2" };
        FakeProcessHost NewHost(bool needsTile) => new(
            p => p.Emit(needsTile ? Transcript.Banner + Transcript.WhiteTile : Transcript.Banner + Transcript.Prompt),
            (p, key) =>
            {
                if (key == 'Q')
                {
                    p.Exit(0);
                }
                else if (!p.Keys.Contains("  ", StringComparison.Ordinal) && needsTile && p.Keys.Length == 1)
                {
                    p.Emit(Transcript.CalibrationComplete + Transcript.Prompt);
                }
                else
                {
                    p.Emit(Transcript.White + Transcript.Prompt);
                }
            });

        FakeProcessHost first = NewHost(needsTile: true);
        var settings = new MeterSettings { DisplayType = "c", CorrectionFile = "ignored.ccss", Observer = "1964_10", Integration = IntegrationMode.Aa };
        await using (SpotreadMeter meter = await OpenAsync(first, options, settings))
        {
            Assert.Equal([MeterPromptKind.WhiteTileCalibration, MeterPromptKind.PositionOnScreen], handler.Kinds);
            Assert.Equal(["-e", "-c", "1", "-Q", "1964_10", "-x"], first.Requests[0].Arguments);
            Measurement reading = await meter.ReadAsync().WaitAsync(TestLimit);
            Assert.Equal(100.0, reading.Y, 6);
        }

        FakeProcessHost second = NewHost(needsTile: false);
        await using (SpotreadMeter meter = await OpenAsync(second, options, settings))
        {
            Assert.Equal(["-N", "-e", "-c", "1", "-Q", "1964_10", "-x"], second.Requests[0].Arguments);
            Assert.Equal(2, handler.Kinds.Count);
        }
    }

    [Fact]
    public async Task Refresh_rate_calibration_at_start_up_shows_white_and_continues()
    {
        var handler = new RecordingPromptHandler();
        var host = new FakeProcessHost(
            p => p.Emit(Transcript.Banner + Transcript.RefreshCalibration),
            (p, key) =>
            {
                if (key == 'Q')
                {
                    p.Exit(0);
                }
                else if (p.Keys.Length == 1)
                {
                    p.Emit("\nRefresh rate = 59.94 Hz\n" + Transcript.Prompt);
                }
                else
                {
                    p.Emit(Transcript.White + Transcript.Prompt);
                }
            });

        await using SpotreadMeter meter = await OpenAsync(host, Options(handler), new MeterSettings { DisplayType = "c" });

        Assert.Equal([MeterPromptKind.RefreshCalibration], handler.Kinds);
        Assert.Equal(" ", host.Last.Keys);
        Measurement reading = await meter.ReadAsync().WaitAsync(TestLimit);
        Assert.Equal(100.0, reading.Y, 6);
    }

    [Fact]
    public async Task Misread_then_success_retries_once()
    {
        FakeProcessHost host = FakeProcessHost.Replaying(
            Transcript.Misread + Transcript.Prompt,
            Transcript.White + Transcript.Prompt);
        await using SpotreadMeter meter = await OpenAsync(host);

        SpotreadReading reading = await meter.ReadAsync(new SpotreadReadRequest()).WaitAsync(TestLimit);

        Assert.Equal(100.0, reading.Measurement.Y, 6);
        Assert.Equal(1, reading.FailedReadRetries);
        Assert.Equal("  ", host.Last.Keys);
        Assert.True(meter.IsOpen);
    }

    [Fact]
    public async Task Communication_problem_is_acknowledged_then_read_again()
    {
        FakeProcessHost host = FakeProcessHost.Replaying(
            Transcript.CommunicationProblem,
            Transcript.Prompt,
            Transcript.White + Transcript.Prompt);
        await using SpotreadMeter meter = await OpenAsync(host);

        SpotreadReading reading = await meter.ReadAsync(new SpotreadReadRequest()).WaitAsync(TestLimit);

        Assert.Equal(100.0, reading.Measurement.Y, 6);
        Assert.Equal(1, reading.FailedReadRetries);
        Assert.Equal("   ", host.Last.Keys);
    }

    [Fact]
    public async Task Second_failed_reading_ends_the_read_and_the_session()
    {
        FakeProcessHost host = FakeProcessHost.Replaying(
            Transcript.Misread + Transcript.Prompt,
            Transcript.Misread + Transcript.Prompt);
        await using SpotreadMeter meter = await OpenAsync(host);

        await Assert.ThrowsAsync<MeterReadFailedException>(() => meter.ReadAsync().WaitAsync(TestLimit));

        Assert.False(meter.IsOpen);
        await meter.CloseAsync().WaitAsync(TestLimit);
        Assert.True(host.Last.HasExited);
        await Assert.ThrowsAsync<MeterException>(() => meter.ReadAsync().WaitAsync(TestLimit));
    }

    [Fact]
    public async Task Retry_that_returns_to_the_prompt_without_a_result_fails()
    {
        FakeProcessHost host = FakeProcessHost.Replaying(
            Transcript.CommunicationProblem,
            Transcript.Prompt,
            Transcript.Prompt);
        await using SpotreadMeter meter = await OpenAsync(host);

        await Assert.ThrowsAsync<MeterReadFailedException>(() => meter.ReadAsync().WaitAsync(TestLimit));

        Assert.False(meter.IsOpen);
    }

    [Fact]
    public async Task Zero_reading_of_a_lit_patch_is_measured_again()
    {
        FakeProcessHost host = FakeProcessHost.Replaying(
            Transcript.Zero + Transcript.Prompt,
            Transcript.Zero + Transcript.Prompt,
            Transcript.White + Transcript.Prompt);
        await using SpotreadMeter meter = await OpenAsync(host);

        SpotreadReading reading = await meter.ReadAsync(new SpotreadReadRequest { PatchDrivesLight = true }).WaitAsync(TestLimit);

        Assert.Equal(100.0, reading.Measurement.Y, 6);
        Assert.Equal(2, reading.NullReadRetries);
        Assert.False(reading.NullReadFlagged);
        Assert.Equal("   ", host.Last.Keys);
    }

    [Fact]
    public async Task Persistent_zero_reading_is_returned_flagged_and_black_is_accepted_at_once()
    {
        FakeProcessHost host = FakeProcessHost.Replaying(
            Transcript.Zero + Transcript.Prompt,
            Transcript.Zero + Transcript.Prompt,
            Transcript.Zero + Transcript.Prompt,
            Transcript.Zero + Transcript.Prompt);
        await using SpotreadMeter meter = await OpenAsync(host);

        SpotreadReading lit = await meter.ReadAsync(new SpotreadReadRequest { PatchDrivesLight = true }).WaitAsync(TestLimit);
        Assert.True(lit.NullReadFlagged);
        Assert.Equal(2, lit.NullReadRetries);
        Assert.Equal(0.0, lit.Measurement.Y);

        SpotreadReading black = await meter.ReadAsync(new SpotreadReadRequest { PatchDrivesLight = false }).WaitAsync(TestLimit);
        Assert.False(black.NullReadFlagged);
        Assert.Equal(0, black.NullReadRetries);
        Assert.Equal("    ", host.Last.Keys);
    }

    [Fact]
    public async Task Consecutive_black_readings_accept_zero_with_undefined_chromaticity()
    {
        const string black = "\n Result is XYZ: 0.000000 0.000000 0.000000, Yxy: 0.000000 -nan nan\n";
        FakeProcessHost host = FakeProcessHost.Replaying(black + Transcript.Prompt, black + Transcript.Prompt, Transcript.White);
        await using SpotreadMeter meter = await OpenAsync(host);

        for (int i = 0; i < 2; i++)
        {
            var reading = await meter.ReadAsync().WaitAsync(TestLimit);
            Assert.Equal((0.0, 0.0, 0.0), (reading.X, reading.Y, reading.Z));
        }

        Assert.Equal(100, (await meter.ReadAsync().WaitAsync(TestLimit)).Y, 6);
        Assert.True(meter.IsOpen);
        Assert.Equal("   ", host.Last.Keys);
    }

    [Fact]
    public async Task Instrument_missing_at_start_up_is_reported()
    {
        var host = new FakeProcessHost(p =>
        {
            p.Emit("Connecting to the instrument ..\nspotread: Error - Instrument initialisation failed with 'Communications failure' + 'No device found'\n");
            p.Exit(1);
        });
        var meter = new SpotreadMeter(Options(), host);

        await Assert.ThrowsAsync<MeterNotFoundException>(() => meter.OpenAsync(new MeterSettings()).WaitAsync(TestLimit));

        Assert.False(meter.IsOpen);
        Assert.Null(meter.Info);
        await meter.DisposeAsync();
        Assert.True(host.Last.Disposed);
    }

    [Fact]
    public async Task Instrument_held_by_another_program_is_reported_as_busy()
    {
        var host = new FakeProcessHost(p =>
        {
            p.Emit("Connecting to the instrument ..\nicoms: did not claim interface 0\nspotread: Error - Instrument initialisation failed with 'Communications failure'\n");
            p.Exit(1);
        });
        var meter = new SpotreadMeter(Options(), host);

        await Assert.ThrowsAsync<MeterBusyException>(() => meter.OpenAsync(new MeterSettings()).WaitAsync(TestLimit));
    }

    [Fact]
    public async Task Rejected_settings_are_reported_as_unsupported()
    {
        var host = new FakeProcessHost(p =>
        {
            p.Emit("Connecting to the instrument ..\nspotread: Error - Instrument doesn't have Colorimeter Calibration Spectral Sample capability\n");
            p.Exit(1);
        });
        var meter = new SpotreadMeter(Options(), host);

        await Assert.ThrowsAsync<MeterUnsupportedModeException>(() => meter.OpenAsync(new MeterSettings()).WaitAsync(TestLimit));
    }

    [Fact]
    public async Task Start_up_that_never_reaches_the_prompt_times_out()
    {
        var host = new FakeProcessHost(p => p.Emit(Transcript.Banner));
        var meter = new SpotreadMeter(Options() with { StartupTimeout = TimeSpan.FromMilliseconds(150) }, host);

        await Assert.ThrowsAsync<MeterTimeoutException>(() => meter.OpenAsync(new MeterSettings()).WaitAsync(TestLimit));

        await meter.CloseAsync().WaitAsync(TestLimit);
        Assert.True(host.Last.HasExited);
    }

    [Fact]
    public async Task No_instrument_listed_when_no_port_is_given()
    {
        var host = new FakeProcessHost(p =>
        {
            p.Emit("usage: spotread [-options] [logfile]\n -c listno            Set instrument port from the following list (default 1)\n    ** No ports found **\n");
            p.Exit(1);
        });
        string tools = Path.Combine(Path.GetTempPath(), "tpgc-meters-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tools);
        try
        {
            File.WriteAllText(Path.Combine(tools, "spotread" + ArgyllLocator.ExecutableSuffix), string.Empty);
            var meter = new SpotreadMeter(Options() with { Port = null, Locator = new ArgyllLocator(tools) }, host);

            await Assert.ThrowsAsync<MeterNotFoundException>(() => meter.OpenAsync(new MeterSettings()).WaitAsync(TestLimit));

            Assert.Equal(["-?"], host.Requests[0].Arguments);
        }
        finally
        {
            Directory.Delete(tools, recursive: true);
        }
    }

    [Fact]
    public async Task Process_dying_mid_read_is_reported()
    {
        var host = new FakeProcessHost(
            p => p.Emit(Transcript.Banner + Transcript.Prompt),
            (p, _) =>
            {
                p.Emit("\nspotread: Error - USB device was removed\n");
                p.Exit(3);
            });
        await using SpotreadMeter meter = await OpenAsync(host);

        var error = await Assert.ThrowsAsync<MeterProcessExitedException>(() => meter.ReadAsync().WaitAsync(TestLimit));

        Assert.Equal(3, error.ExitCode);
        Assert.Contains("USB device was removed", error.Message);
        Assert.False(meter.IsOpen);
    }

    [Fact]
    public async Task Read_timeout_closes_the_session_so_a_late_result_cannot_be_used()
    {
        var host = new FakeProcessHost(p => p.Emit(Transcript.Banner + Transcript.Prompt), (p, key) =>
        {
            // Never answers a reading; ignores the request to quit as a wedged process would.
        });
        await using SpotreadMeter meter = await OpenAsync(host);

        await Assert.ThrowsAsync<MeterTimeoutException>(
            () => meter.ReadAsync(new SpotreadReadRequest { Timeout = TimeSpan.FromMilliseconds(150) }).WaitAsync(TestLimit));

        Assert.False(meter.IsOpen);
        await meter.CloseAsync().WaitAsync(TestLimit);
        Assert.Equal(" Q", host.Last.Keys);
        Assert.True(host.Last.Killed);
        Assert.True(host.Last.InputClosed);
        await Assert.ThrowsAsync<MeterException>(() => meter.ReadAsync().WaitAsync(TestLimit));
    }

    [Fact]
    public async Task A_series_time_limit_ends_the_reading_and_the_session_reopens_with_a_new_integration()
    {
        var answers = 0;
        var host = new FakeProcessHost(p => p.Emit(Transcript.Banner + Transcript.Prompt), (p, key) =>
        {
            if (key is 'Q' or 'q')
            {
                p.Exit(0);
                return;
            }

            // The first process never answers; the restarted one reads at once.
            if (key == ' ' && answers++ > 0) p.Emit(Transcript.White + Transcript.Prompt);
        });
        await using SpotreadMeter meter = await OpenAsync(host);
        ISeriesMeter series = meter;

        Assert.True(series.CanRestartUnattended);
        await Assert.ThrowsAsync<MeterTimeoutException>(() => series.ReadAsync(TimeSpan.FromMilliseconds(150)).WaitAsync(TestLimit));
        Assert.False(meter.IsOpen);
        Assert.Equal("l", series.Settings!.DisplayType);

        await meter.CloseAsync().WaitAsync(TestLimit);
        await meter.OpenAsync(series.Settings with { Integration = IntegrationMode.Aaa }).WaitAsync(TestLimit);

        Assert.Equal(["-e", "-y", "l", "-c", "1", "-x", "-Y", "aaa"], host.Requests[^1].Arguments);
        Assert.Equal(IntegrationMode.Aaa, series.Settings!.Integration);
        Assert.Equal(100.0, (await series.ReadAsync(TimeSpan.FromSeconds(5)).WaitAsync(TestLimit)).Y, 6);
    }

    [Fact]
    public void A_spectrometer_cannot_be_restarted_unattended()
    {
        Assert.False(new SpotreadMeter(Options() with { Kind = MeterKind.Spectrometer }, FakeProcessHost.Replaying()).CanRestartUnattended);
        Assert.True(new SpotreadMeter(Options(), FakeProcessHost.Replaying()).CanRestartUnattended);
    }

    [Fact]
    public async Task Cancelling_a_read_throws_and_closes_the_session()
    {
        var host = new FakeProcessHost(p => p.Emit(Transcript.Banner + Transcript.Prompt), (p, key) =>
        {
            if (key == 'Q')
            {
                p.Exit(0);
            }
        });
        await using SpotreadMeter meter = await OpenAsync(host);
        using var cancel = new CancellationTokenSource();

        Task<Measurement> read = meter.ReadAsync(cancel.Token);
        await Task.Delay(100);
        Assert.False(read.IsCompleted);
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TestLimit));
        Assert.False(meter.IsOpen);
        await meter.CloseAsync().WaitAsync(TestLimit);
        Assert.True(host.Last.HasExited);
        Assert.False(host.Last.Killed);
    }

    [Fact]
    public async Task A_token_cancelled_before_the_read_sends_no_key()
    {
        FakeProcessHost host = FakeProcessHost.Replaying(Transcript.White + Transcript.Prompt);
        await using SpotreadMeter meter = await OpenAsync(host);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => meter.ReadAsync(cancel.Token));

        Assert.Equal(string.Empty, host.Last.Keys);
        Assert.True(meter.IsOpen);
    }

    [Fact]
    public async Task Close_while_reading_ends_the_read_and_the_process()
    {
        var host = new FakeProcessHost(p => p.Emit(Transcript.Banner + Transcript.Prompt), (p, key) =>
        {
            if (key == 'Q')
            {
                p.Exit(0);
            }
        });
        SpotreadMeter meter = await OpenAsync(host);

        Task<Measurement> read = meter.ReadAsync();
        await Task.Delay(100);
        Assert.False(read.IsCompleted);
        await meter.CloseAsync().WaitAsync(TestLimit);

        var error = await Assert.ThrowsAsync<MeterException>(() => read.WaitAsync(TestLimit));
        Assert.Contains("closed", error.Message);
        Assert.False(meter.IsOpen);
        Assert.True(host.Last.HasExited);
        Assert.Equal(" Q", host.Last.Keys);
        await meter.DisposeAsync();
    }

    [Fact]
    public async Task Quit_is_confirmed_when_spotread_asks_again()
    {
        var host = new FakeProcessHost(p => p.Emit(Transcript.Banner + Transcript.Prompt), (p, key) =>
        {
            if (key != 'Q')
            {
                return;
            }

            if (p.Keys.Count(c => c == 'Q') == 1)
            {
                p.Emit("\nSpot read failed due to the user aborting.\nHit Esc or Q to give up, any other key to retry:");
            }
            else
            {
                p.Exit(0);
            }
        });
        SpotreadMeter meter = await OpenAsync(host);

        await meter.CloseAsync().WaitAsync(TestLimit);

        Assert.Equal("QQ", host.Last.Keys);
        Assert.False(host.Last.Killed);
    }

    [Fact]
    public async Task Meter_can_be_opened_again_after_closing()
    {
        FakeProcessHost host = FakeProcessHost.Replaying(Transcript.White + Transcript.Prompt, Transcript.Red + Transcript.Prompt);
        var meter = new SpotreadMeter(Options(), host);
        await meter.OpenAsync(new MeterSettings()).WaitAsync(TestLimit);
        await Assert.ThrowsAsync<MeterException>(() => meter.OpenAsync(new MeterSettings()).WaitAsync(TestLimit));
        await meter.ReadAsync().WaitAsync(TestLimit);
        await meter.CloseAsync().WaitAsync(TestLimit);

        await meter.OpenAsync(new MeterSettings { DisplayType = "c" }).WaitAsync(TestLimit);
        Measurement red = await meter.ReadAsync().WaitAsync(TestLimit);

        Assert.Equal(2, host.Processes.Count);
        Assert.Equal(21.26, red.Y, 6);
        Assert.Contains("c", meter.LastArguments);
        await meter.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => meter.ReadAsync());
    }

    [Fact]
    public async Task Calibration_on_request_sends_k_and_waits_for_the_prompt()
    {
        var handler = new RecordingPromptHandler();
        var host = new FakeProcessHost(p => p.Emit(Transcript.Banner + Transcript.Prompt), (p, key) =>
        {
            switch (key)
            {
                case 'Q':
                    p.Exit(0);
                    break;
                case 'k':
                    p.Emit(Transcript.DarkCalibration);
                    break;
                default:
                    p.Emit(Transcript.CalibrationComplete + Transcript.Prompt);
                    break;
            }
        });
        await using SpotreadMeter meter = await OpenAsync(host, Options(handler) with { UsbId = "085c:0a00" });

        await meter.CalibrateAsync().WaitAsync(TestLimit);

        Assert.Equal("k ", host.Last.Keys);
        Assert.Equal([MeterPromptKind.DarkCalibration, MeterPromptKind.PositionOnScreen], handler.Kinds);
        Assert.True(meter.IsOpen);
    }

    [Fact]
    public async Task Reading_before_opening_is_an_error()
    {
        var meter = new SpotreadMeter(Options(), FakeProcessHost.Replaying());
        await Assert.ThrowsAsync<MeterException>(() => meter.ReadAsync());
        await meter.CloseAsync();
    }
}

public class SpotreadCommandLineTests
{
    private static string TempCorrection(string extension, string refresh)
    {
        string path = Path.Combine(Path.GetTempPath(), "tpgc-" + Guid.NewGuid().ToString("N") + extension);
        File.WriteAllText(path, "CCSS\n\nDESCRIPTOR \"Test\"\nTECHNOLOGY \"Test\"\nDISPLAY_TYPE_REFRESH \"" + refresh + "\"\nBEGIN_DATA_FORMAT\n");
        return path;
    }

    [Fact]
    public void Colorimeter_with_spectral_samples_takes_its_display_type_from_the_file()
    {
        string path = TempCorrection(".ccss", "YES");
        try
        {
            var settings = new MeterSettings
            {
                DisplayType = "l", CorrectionFile = path, Observer = "1964_10", RefreshRate = 59.94, Integration = IntegrationMode.Aa,
            };
            IReadOnlyList<string> arguments = SpotreadCommandLine.BuildArguments(
                new SpotreadOptions { UsbId = "0765:5020" }, settings, 2, skipInitialCalibration: true);

            Assert.Equal(["-e", "-y", "c", "-X", path, "-c", "2", "-x", "-Y", "aa", "-Y", "R:59.94"], arguments);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_correction_file_is_left_out()
    {
        var settings = new MeterSettings { DisplayType = "c", CorrectionFile = Path.Combine(Path.GetTempPath(), "missing-file.ccss") };
        Assert.Equal(["-e", "-y", "c", "-c", "1", "-x"], SpotreadCommandLine.BuildArguments(new SpotreadOptions(), settings, 1, false));
    }

    [Fact]
    public void SpyderX_keeps_a_matrix_drops_spectral_samples_and_the_refresh_override()
    {
        string ccss = TempCorrection(".ccss", "YES");
        string ccmx = TempCorrection(".ccmx", "NO");
        try
        {
            var options = new SpotreadOptions { UsbId = "085C:0A00" };
            Assert.Equal(
                ["-N", "-e", "-y", "e", "-c", "1", "-x"],
                SpotreadCommandLine.BuildArguments(options, new MeterSettings { DisplayType = "e", CorrectionFile = ccss, RefreshRate = 60 }, 1, true));
            Assert.Equal(
                ["-e", "-y", "e", "-X", ccmx, "-c", "1", "-x"],
                SpotreadCommandLine.BuildArguments(options, new MeterSettings { DisplayType = "e", CorrectionFile = ccmx, RefreshRate = 60 }, 1, false));
        }
        finally
        {
            File.Delete(ccss);
            File.Delete(ccmx);
        }
    }

    [Fact]
    public void Spectrometer_gets_no_display_type_correction_or_low_light_flag()
    {
        string ccss = TempCorrection(".ccss", "NO");
        try
        {
            var options = new SpotreadOptions { Kind = MeterKind.Spectrometer };
            var settings = new MeterSettings { DisplayType = "c", CorrectionFile = ccss, Observer = "2015_10", Integration = IntegrationMode.Aa, RefreshRate = 120 };
            Assert.Equal(
                ["-N", "-e", "-c", "3", "-Q", "2015_10", "-x", "-Y", "R:120"],
                SpotreadCommandLine.BuildArguments(options, settings, 3, true));
            Assert.Equal(
                ["-e", "-c", "3", "-x"],
                SpotreadCommandLine.BuildArguments(options, new MeterSettings { Observer = "1931_2" }, 3, false));
        }
        finally
        {
            File.Delete(ccss);
        }
    }

    [Theory]
    [InlineData(IntegrationMode.A, "a")]
    [InlineData(IntegrationMode.Aa, "aa")]
    [InlineData(IntegrationMode.Aaa, "aaa")]
    public void Low_light_mode_selects_the_integration_flag(IntegrationMode mode, string flag)
    {
        IReadOnlyList<string> arguments = SpotreadCommandLine.BuildArguments(
            new SpotreadOptions(), new MeterSettings { Integration = mode }, 1, false);
        Assert.Equal(["-e", "-y", "l", "-c", "1", "-x", "-Y", flag], arguments);
    }

    [Fact]
    public void Normal_integration_adds_no_low_light_flag()
    {
        IReadOnlyList<string> arguments = SpotreadCommandLine.BuildArguments(new SpotreadOptions(), new MeterSettings(), 1, false);
        Assert.Equal(["-e", "-y", "l", "-c", "1", "-x"], arguments);
    }

    [Fact]
    public void Environment_supplies_the_unlock_key_unless_one_is_set()
    {
        IReadOnlyDictionary<string, string> fresh = SpotreadCommandLine.BuildEnvironment(new SpotreadOptions { DisableAio = true }, null);
        Assert.Equal(SpotreadCommandLine.DefaultUnlockKey, fresh["I1D3_ESCAPE"]);
        Assert.Equal("1", fresh["I1D3_DISABLE_AIO"]);
        Assert.Equal("1", fresh["ARGYLL_NOT_INTERACTIVE"]);

        IReadOnlyDictionary<string, string> kept = SpotreadCommandLine.BuildEnvironment(new SpotreadOptions(), "0011223344556677");
        Assert.Equal("0011223344556677", kept["I1D3_ESCAPE"]);
        Assert.False(kept.ContainsKey("I1D3_DISABLE_AIO"));
    }

    [Fact]
    public void Read_policy_matches_the_measurement_rules()
    {
        Assert.Equal(90, SpotreadReadPolicy.TimeoutForStimulus(50).TotalSeconds);
        Assert.Equal(120, SpotreadReadPolicy.TimeoutForStimulus(25).TotalSeconds);
        Assert.Equal(140, SpotreadReadPolicy.TimeoutForStimulus(5).TotalSeconds);
        Assert.Equal(300, SpotreadReadPolicy.ClampTimeout(TimeSpan.FromSeconds(900), TimeSpan.FromSeconds(90)).TotalSeconds);
        Assert.Equal(90, SpotreadReadPolicy.ClampTimeout(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(90)).TotalSeconds);

        Assert.True(SpotreadReadPolicy.PatchDrivesLight(0, 0, 0, 10));
        Assert.False(SpotreadReadPolicy.PatchDrivesLight(16, 16, 16, 0));
        Assert.False(SpotreadReadPolicy.PatchDrivesLight(64, 64, 64, 0, 1023));
        Assert.True(SpotreadReadPolicy.PatchDrivesLight(255, 0, 0, 0));
        Assert.True(SpotreadReadPolicy.PatchDrivesLight(65, 0, 0, 0, 1023));

        Assert.True(SpotreadReadPolicy.IsNullReading(0, 0, 0));
        Assert.True(SpotreadReadPolicy.IsNullReading(0.2, 0.3333, 0.3333));
        Assert.False(SpotreadReadPolicy.IsNullReading(0.2, 0.31, 0.33));
        Assert.False(SpotreadReadPolicy.IsNullReading(80, 0.333333, 0.333333));
    }

    [Fact]
    public void Locator_uses_the_configured_folder_and_the_platform_suffix()
    {
        string folder = Path.Combine(Path.GetTempPath(), "tpgc-locator-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "bin"));
        try
        {
            string suffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
            Assert.Equal(suffix, ArgyllLocator.ExecutableSuffix);
            var locator = new ArgyllLocator(folder);
            Assert.Equal(Path.Combine(folder, "spotread" + suffix), locator.Spotread);
            Assert.False(locator.TryFindTool("ccxxmake", out _));
            Assert.Throws<MeterException>(() => locator.RequireTool("ccxxmake"));
            Assert.Throws<ArgumentException>(() => locator.GetToolPath("../evil"));

            File.WriteAllText(Path.Combine(folder, "bin", "spotread" + suffix), string.Empty);
            var withBin = new ArgyllLocator(folder);
            Assert.Equal(Path.Combine(folder, "bin"), withBin.ToolsDirectory);
            Assert.True(withBin.TryFindTool("spotread", out _));

            var byDefault = new ArgyllLocator(null, folder);
            if (Environment.GetEnvironmentVariable(ArgyllLocator.EnvironmentVariable) is null)
            {
                Assert.Equal(Path.Combine(folder, "argyll"), byDefault.ToolsDirectory);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
