using Tpgc.Core.Meters;

namespace Tpgc.Meters.Tests;

public class MeterDetectorTests
{
    private const string WindowsListing =
        "Measure spot values, Version 3.5.0\n" +
        "Author: Graeme W. Gill, licensed under the AGPL Version 3\n" +
        "Diagnostic: Usage requested\n" +
        "usage: spotread [-options] [logfile]\n" +
        " -v                   Verbose mode\n" +
        " -c listno            Set instrument port from the following list (default 1)\n" +
        "    1 = 'usb:/bus0/dev1/ (X-Rite i1 DisplayPro, ColorMunki Display)'\n" +
        "    2 = 'usb:/bus0/dev2/ (X-Rite i1 Pro 2)'\n" +
        "    3 = 'usb:/bus0/dev3/ (Datacolor SpyderX)'\n" +
        "    4 = 'COM3'\n" +
        " -t                   Use transmission measurement mode\n" +
        " -x                   Display Yxy instead of Lab\n";

    private const string LinuxListing =
        " -c listno            Set instrument port from the following list (default 1)\r\n" +
        "    1 = '/dev/bus/usb/001/005 (Xrite i1 DisplayPro, ColorMunki Display)'\r\n" +
        "    2 = '/dev/bus/usb/001/007'\r\n" +
        "    3 = '/dev/ttyS0'\r\n";

    private const string EmptyListing =
        "usage: spotread [-options] [logfile]\n" +
        " -c listno            Set instrument port from the following list (default 1)\n" +
        "    ** No ports found **\n" +
        " -t                   Use transmission measurement mode\n";

    [Fact]
    public void Windows_listing_gives_model_port_and_kind()
    {
        IReadOnlyList<DetectedInstrument> found = MeterDetector.ParseListing(WindowsListing);

        Assert.Equal(3, found.Count);

        DetectedInstrument colorimeter = found[0];
        Assert.Equal(1, colorimeter.Port);
        Assert.Equal("usb:/bus0/dev1/", colorimeter.DevicePath);
        Assert.Equal("X-Rite i1 DisplayPro, ColorMunki Display", colorimeter.Model);
        Assert.Equal(MeterKind.Colorimeter, colorimeter.Kind);
        Assert.True(colorimeter.SupportsCcss);
        Assert.True(colorimeter.SupportsCcmx);
        Assert.True(colorimeter.SupportsDisplayType);
        Assert.True(colorimeter.SupportsRefreshOverride);
        Assert.True(colorimeter.SupportsLowLightIntegration);
        Assert.False(colorimeter.SupportsObserver);
        Assert.False(colorimeter.NeedsOperatorCalibration);

        DetectedInstrument spectrometer = found[1];
        Assert.Equal(2, spectrometer.Port);
        Assert.Equal(MeterKind.Spectrometer, spectrometer.Kind);
        Assert.False(spectrometer.SupportsCcss);
        Assert.False(spectrometer.SupportsCcmx);
        Assert.False(spectrometer.SupportsDisplayType);
        Assert.False(spectrometer.SupportsLowLightIntegration);
        Assert.True(spectrometer.SupportsObserver);
        Assert.True(spectrometer.NeedsOperatorCalibration);

        DetectedInstrument spyder = found[2];
        Assert.Equal("Datacolor SpyderX", spyder.Model);
        Assert.Equal("085c:0a00", spyder.UsbId);
        Assert.Equal(MeterKind.Colorimeter, spyder.Kind);
        Assert.False(spyder.SupportsCcss);
        Assert.True(spyder.SupportsCcmx);
        Assert.False(spyder.SupportsRefreshOverride);
        Assert.True(spyder.NeedsOperatorCalibration);
    }

    [Fact]
    public void Serial_ports_are_listed_only_on_request()
    {
        IReadOnlyList<DetectedInstrument> found = MeterDetector.ParseListing(WindowsListing, includeSerialPorts: true);

        Assert.Equal(4, found.Count);
        Assert.False(found[3].IsUsb);
        Assert.Equal("COM3", found[3].DevicePath);
        Assert.Null(found[3].Kind);
    }

    [Fact]
    public void Usb_id_from_the_operating_system_names_the_instrument()
    {
        var ids = new Dictionary<string, string?>
        {
            ["/dev/bus/usb/001/005"] = "0765:5020",
            ["/dev/bus/usb/001/007"] = "0971:2000",
        };

        IReadOnlyList<DetectedInstrument> found = MeterDetector.ParseListing(LinuxListing, path => ids.GetValueOrDefault(path));

        Assert.Equal(2, found.Count);
        Assert.Equal("Calibrite/X-Rite i1Display Pro Plus", found[0].Model);
        Assert.Equal("0765:5020", found[0].UsbId);
        Assert.Equal(MeterKind.Colorimeter, found[0].Kind);
        Assert.True(found[0].SupportsCcss);
        Assert.Equal("X-Rite i1Pro / i1Pro 2", found[1].Model);
        Assert.Equal(MeterKind.Spectrometer, found[1].Kind);
        Assert.Equal(new MeterInfo("X-Rite i1Pro / i1Pro 2", MeterKind.Spectrometer), found[1].ToMeterInfo());
    }

    [Fact]
    public void Entry_without_a_description_is_a_usb_meter_of_unknown_kind()
    {
        IReadOnlyList<DetectedInstrument> found = MeterDetector.ParseListing(LinuxListing);

        Assert.Equal("USB Meter", found[1].Model);
        Assert.Null(found[1].Kind);
        Assert.Null(found[1].UsbId);
        Assert.True(found[1].SupportsCcmx);
    }

    [Fact]
    public void Forced_kind_overrides_the_tables()
    {
        IReadOnlyList<DetectedInstrument> found = MeterDetector.ParseListing(LinuxListing, forcedKind: MeterKind.Spectrometer);
        Assert.All(found, i => Assert.Equal(MeterKind.Spectrometer, i.Kind));
    }

    [Fact]
    public void Simulator_and_empty_listings_parse()
    {
        Assert.Empty(MeterDetector.ParseListing(EmptyListing));
        Assert.Empty(MeterDetector.ParseListing(string.Empty));

        DetectedInstrument simulated = Assert.Single(MeterDetector.ParseListing(
            "usage: spotread_sim [-options] [logfile]\n -c listno            Choose instrument from the following list (default 1)\n" +
            "    99 = '/dev/bus/usb/099/099 (PGenerator Simulated Meter)'\n"));
        Assert.Equal(99, simulated.Port);
        Assert.Equal("PGenerator Simulated Meter", simulated.Model);
    }

    [Theory]
    [InlineData("X-Rite i1 DisplayPro, ColorMunki Display", MeterKind.Colorimeter)]
    [InlineData("Datacolor Spyder5", MeterKind.Colorimeter)]
    [InlineData("GretagMacbeth Huey", MeterKind.Colorimeter)]
    [InlineData("Klein K-10", MeterKind.Colorimeter)]
    [InlineData("X-Rite i1 Pro 3", MeterKind.Spectrometer)]
    [InlineData("X-Rite ColorMunki", MeterKind.Spectrometer)]
    [InlineData("JETI specbos 1211", MeterKind.Spectrometer)]
    [InlineData("Colorimetry Research CR-250", MeterKind.Spectrometer)]
    [InlineData("i1 Studio", MeterKind.Spectrometer)]
    public void Kind_is_worked_out_from_the_name(string name, MeterKind expected)
    {
        Assert.Equal(expected, MeterDetector.KindFromName(name));
    }

    [Fact]
    public void Unrecognised_name_has_no_kind()
    {
        Assert.Null(MeterDetector.KindFromName("Mystery Device 9000"));
        Assert.Null(MeterDetector.KindFromName(null));
    }

    [Fact]
    public void Port_is_chosen_by_usb_id_then_number_then_first()
    {
        IReadOnlyList<DetectedInstrument> found = MeterDetector.ParseListing(WindowsListing);

        Assert.Equal(3, MeterDetector.ChoosePort(found, 1, "085C:0A00"));
        Assert.Equal(2, MeterDetector.ChoosePort(found, 2, "ffff:0000"));
        Assert.Equal(1, MeterDetector.ChoosePort(found, 9, null));
        Assert.Null(MeterDetector.ChoosePort([], 1, null));
    }

    [Fact]
    public void Same_model_meters_keep_the_selected_port()
    {
        var first = new DetectedInstrument { Port = 1, Model = "SpyderX", DevicePath = "usb:/bus0/dev1/", UsbId = "085c:0a00" };
        var second = first with { Port = 2, DevicePath = "usb:/bus0/dev2/" };
        Assert.Equal(2, MeterDetector.ChoosePort([first, second], 2, first.UsbId));
        Assert.Null(MeterDetector.ChoosePort([first, second], 3, first.UsbId));
        Assert.Equal(2, MeterDetector.ChoosePort([second], 3, first.UsbId));
    }

    [Fact]
    public void Loader_failure_is_recognised()
    {
        Assert.Equal(
            "spotread: error while loading shared libraries: libusb-1.0.so.0: cannot open shared object file",
            MeterDetector.FindRuntimeError("\nspotread: error while loading shared libraries: libusb-1.0.so.0: cannot open shared object file\n"));
        Assert.Null(MeterDetector.FindRuntimeError(WindowsListing));
    }

    [Fact]
    public async Task Detect_runs_the_listing_and_parses_it()
    {
        var host = new FakeProcessHost(p =>
        {
            p.EmitInPieces(WindowsListing, 11);
            p.Exit(1);
        });
        var detector = new MeterDetector(new ArgyllLocator(Path.GetTempPath()), host) { CheckToolExists = false };

        DetectionResult result = await detector.DetectAsync();

        Assert.True(result.SpotreadAvailable);
        Assert.True(result.Detected);
        Assert.Equal(3, result.Instruments.Count);
        ProcessStartRequest request = Assert.Single(host.Requests);
        Assert.Equal(["-?"], request.Arguments);
        Assert.Equal("1", request.Environment["ARGYLL_NOT_INTERACTIVE"]);
        Assert.Empty(host.Last.Writes);
        Assert.True(host.Last.Disposed);

        SpotreadOptions options = SpotreadOptions.ForInstrument(result.Instruments[1]);
        Assert.Equal(2, options.Port);
        Assert.Equal(MeterKind.Spectrometer, options.Kind);
    }

    [Fact]
    public async Task Listing_that_hangs_is_cut_off()
    {
        var host = new FakeProcessHost(p => p.Emit(WindowsListing));
        var detector = new MeterDetector(new ArgyllLocator(Path.GetTempPath()), host)
        {
            CheckToolExists = false,
            ListTimeout = TimeSpan.FromMilliseconds(150),
        };

        DetectionResult result = await detector.DetectAsync();

        Assert.Equal(3, result.Instruments.Count);
        Assert.True(host.Last.Killed);
    }

    [Fact]
    public async Task Missing_spotread_is_reported_without_starting_anything()
    {
        var host = new FakeProcessHost(_ => { });
        var detector = new MeterDetector(new ArgyllLocator(Path.Combine(Path.GetTempPath(), "tpgc-no-argyll")), host);

        DetectionResult result = await detector.DetectAsync();

        Assert.False(result.SpotreadAvailable);
        Assert.False(result.Detected);
        Assert.NotNull(result.Error);
        Assert.Empty(host.Requests);
    }
}
