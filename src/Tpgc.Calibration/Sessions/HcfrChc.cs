using System.Buffers.Binary;
using System.Text;

namespace Tpgc.Calibration.Sessions;

/// <summary>One colour of an HCFR document: XYZ in cd/m², or not measured.</summary>
public sealed record ChcColor(double X, double Y, double Z, bool Valid = true)
{
    public static ChcColor Invalid { get; } = new(HcfrChc.InvalidXyz, HcfrChc.InvalidXyz, HcfrChc.InvalidXyz, false);
}

/// <summary>A colour of a sparse ColorChecker array and its slot.</summary>
public sealed record ChcIndexedColor(int Index, ChcColor Color);

/// <summary>The analysis preferences stored at the head of an HCFR measurement block.</summary>
public sealed class ChcPreferences
{
    public double Bt2390BlackStart { get; set; } = 1;
    public double Bt2390WhiteStart { get; set; }
    public double Bt2390WhiteStart1 { get; set; } = 25;
    public double TargetSystemGamma { get; set; } = 1.2;
    public double MasterMinLuminance { get; set; }
    public double MasterMaxLuminance { get; set; } = 1000;
    public double TargetMinLuminance { get; set; }
    public double TargetMaxLuminance { get; set; } = 100;
    public double ContentMaxLuminance { get; set; } = 1000;
    public double FrameAverageMaxLuminance { get; set; } = 400;
    public bool UseToneMap { get; set; }
    public bool OverrideTargets { get; set; }
    public double DiffuseLuminance { get; set; } = 94.3784;
    public int NearWhiteClipColumn { get; set; } = 101;
    public int WhiteTarget { get; set; }
    public int ColorCheckerMode { get; set; }
    public int ColorStandard { get; set; } = 2;
    public int DeltaEFormula { get; set; } = 3;
    public int GrayscaleDeltaE { get; set; } = 3;
    public int GrayWorldWeight { get; set; }
    public int GammaOffsetType { get; set; } = 4;
    public double GammaReference { get; set; } = 2.4;
    public double GammaRelative { get; set; }
    public double GammaSplit { get; set; } = 100;
    public double ManualWhiteX { get; set; } = 0.3127;
    public double ManualWhiteY { get; set; } = 0.3290;
    public bool UseMeasuredGamma { get; set; }
    public double ManualBlueX { get; set; } = 0.15;
    public double ManualRedX { get; set; } = 0.64;
    public double ManualGreenX { get; set; } = 0.30;
    public double ManualBlueY { get; set; } = 0.06;
    public double ManualRedY { get; set; } = 0.33;
    public double ManualGreenY { get; set; } = 0.60;
    public bool OverrideBlack { get; set; }
    public ChcColor UserBlack { get; set; } = new(0, 0, 0);
}

/// <summary>The measurement block of an HCFR .chc document.</summary>
public sealed class ChcDocument
{
    public static readonly string[] SaturationNames = ["red", "green", "blue", "yellow", "cyan", "magenta"];
    public static readonly string[] FixedNames =
        ["redPrimary", "greenPrimary", "bluePrimary", "yellowSecondary", "cyanSecondary", "magentaSecondary", "onOffBlack", "onOffWhite", "ansiBlack", "ansiWhite", "primeWhite"];

    public int FileVersion { get; set; } = 3;
    public int MeasurementVersion { get; set; } = 17;
    public ChcPreferences Preferences { get; set; } = new();
    public List<ChcColor> Grayscale { get; set; } = [];
    public List<ChcColor> NearBlack { get; set; } = [];
    public List<ChcColor> NearWhite { get; set; } = [];

    /// <summary>The six saturation sweeps, keyed by <see cref="SaturationNames"/>.</summary>
    public Dictionary<string, List<ChcColor>> Saturations { get; set; } = SaturationNames.ToDictionary(n => n, _ => new List<ChcColor>());

    public int ColorCheckerDeclared { get; set; } = 1000;
    public List<ChcIndexedColor> ColorChecker { get; set; } = [];
    public int ColorCheckerMasterDeclared { get; set; } = 5000;
    public List<ChcIndexedColor> ColorCheckerMaster { get; set; } = [];
    public List<ChcColor> Free { get; set; } = [];

    /// <summary>Primaries, secondaries and reference whites/blacks keyed by <see cref="FixedNames"/>; missing means not measured.</summary>
    public Dictionary<string, ChcColor> Fixed { get; set; } = [];

    public string Notes { get; set; } = "";
    public bool IreScaleMode { get; set; }

    /// <summary>"limited" or "full" from the generator object after the measurements, or null.</summary>
    public string? GeneratorRange { get; set; }

    /// <summary>Measured (valid) colours in the whole document.</summary>
    public int ValidCount =>
        Grayscale.Count(c => c.Valid) + NearBlack.Count(c => c.Valid) + NearWhite.Count(c => c.Valid)
        + Saturations.Values.Sum(l => l.Count(c => c.Valid)) + ColorChecker.Count(c => c.Color.Valid)
        + ColorCheckerMaster.Count(c => c.Color.Valid) + Free.Count(c => c.Valid) + Fixed.Values.Count(c => c.Valid);
}

/// <summary>A .chc file that cannot be read, and where.</summary>
public sealed class ChcFormatException(string message, long? offset = null)
    : Exception(offset is null ? message : message + " at byte " + offset)
{
    public long? Offset { get; } = offset;
}

/// <summary>
/// Reads and writes HCFR .chc documents (file versions 1 to 3, measurement versions 1 to 17).
/// Only the measurement block is interpreted; a written file carries a fixed v17 document tail
/// (simulated sensor and GDI generator objects) whose RGB range flag follows the session.
/// </summary>
public static class HcfrChc
{
    public const double InvalidXyz = -99999.99;
    private const double InvalidLimit = -99999;
    private const string FileMagic = "COLORHCF";
    private const string MatrixMagic = "taMCCxir";
    private const int MaxFileBytes = 32 * 1024 * 1024, MaxItems = 100000, MaxMatrix = 1000000, MaxBands = 65536, MaxString = 1024 * 1024;
    private const string TailBase64 = "//8BABAAQ1NpbXVsYXRlZFNlbnNvcnRhTUNDeGlyAQAAAAMAAAADAAAAAAAAAAAA8D8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAADwPwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAPA/AQAAAAAAAAADAAAAAADIQgEAAAABAAAAAQAAAA8AAAB0YU1DQ3hpcgEAAAADAAAAAwAAAHsUrkfheuQ/H4XrUbge1T+gHoXrUbiePzMzMzMzM9M/MzMzMzMz4z+YmZmZmZm5PzMzMzMzM8M/uB6F61G4rj9I4XoUrkfpP3RhTUNDeGlyAQAAAAEAAAADAAAAiGNd3EYD1D91kxgEVg7VPwMJih9j7tY/AAACAAAAAAAAAAAA8D8CAAAAAQAAAAMAAAABAAAAAQAAAHsUrkfheoQ/AQAAAOxRuB6F67E///8BAA0AQ0dESUdlbmVyYXRvcgYAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAADAAAAAAAAAAAAAAAKAAAAAAAAAGQAAAAAAAAABgAAAAEAAAAAAAAAAQAAAAEAAAADAAAA///////////4////4f///wAAAAAAAAAAtgMAANoCAAAAAAAAAQAAAAEAAADpoQAAARUABQ==";

    // ---- Reading ----

    private sealed class Reader(byte[] bytes)
    {
        public readonly byte[] Bytes = bytes;
        public int Offset;

        private void Need(long size, string what)
        {
            if (size < 0 || Offset + size > Bytes.Length) throw new ChcFormatException("Unexpected end of CHC while reading " + what, Offset);
        }

        public byte U8(string what) { Need(1, what); return Bytes[Offset++]; }
        public ushort U16(string what) { Need(2, what); var v = BinaryPrimitives.ReadUInt16LittleEndian(Bytes.AsSpan(Offset)); Offset += 2; return v; }
        public uint U32(string what) { Need(4, what); var v = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(Offset)); Offset += 4; return v; }
        public int I32(string what) { Need(4, what); var v = BinaryPrimitives.ReadInt32LittleEndian(Bytes.AsSpan(Offset)); Offset += 4; return v; }

        public double F64(string what)
        {
            Need(8, what);
            var v = BinaryPrimitives.ReadDoubleLittleEndian(Bytes.AsSpan(Offset));
            if (!double.IsFinite(v)) throw new ChcFormatException("Non-finite number in " + what, Offset);
            Offset += 8;
            return v;
        }

        public string Ascii(int size, string what) { Need(size, what); var s = Encoding.ASCII.GetString(Bytes, Offset, size); Offset += size; return s; }

        public int Count(string what, int limit = MaxItems)
        {
            int at = Offset;
            uint v = U32(what);
            if (v > limit) throw new ChcFormatException(what + " count exceeds safety limit", at);
            return (int)v;
        }
    }

    public static ChcDocument Parse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > MaxFileBytes) throw new ChcFormatException("CHC file exceeds size limit", 0);
        var r = new Reader(bytes);
        if (r.Ascii(8, "file signature") != FileMagic) throw new ChcFormatException("Not an HCFR CHC file", 0);
        uint fileVersion = r.U32("file version");
        if (fileVersion is < 1 or > 3) throw new ChcFormatException("Unsupported CHC file version " + fileVersion, 8);
        uint version = r.U32("measurement version");
        if (version is < 1 or > 17) throw new ChcFormatException("Unsupported CHC measurement version " + version, 12);
        var doc = new ChcDocument { FileVersion = (int)fileVersion, MeasurementVersion = (int)version };
        doc.Preferences = ReadPreferences(r, (int)version);
        doc.Grayscale = ReadArray(r, "grayscale");
        if (version > 2)
        {
            doc.NearBlack = ReadArray(r, "nearBlack");
            doc.NearWhite = ReadArray(r, "nearWhite");
        }
        if (version > 1)
        {
            foreach (var name in ChcDocument.SaturationNames) doc.Saturations[name] = ReadArray(r, name + "Saturation");
            if (version >= 8)
            {
                (doc.ColorCheckerDeclared, doc.ColorChecker) = version <= 12 ? Indexed(ReadArray(r, "colorChecker")) : ReadSparse(r, "colorChecker");
                if (version >= 10)
                    (doc.ColorCheckerMasterDeclared, doc.ColorCheckerMaster) = version <= 12 ? Indexed(ReadArray(r, "colorCheckerMaster")) : ReadSparse(r, "colorCheckerMaster");
            }
        }
        doc.Free = ReadArray(r, "freeMeasurements");
        foreach (var name in ChcDocument.FixedNames.Take(10)) doc.Fixed[name] = ReadColor(r, name);
        if (version > 8) doc.Fixed["primeWhite"] = ReadColor(r, "primeWhite");
        doc.Notes = ReadString(r);
        if (version is > 4 and < 7)
        {
            r.I32("legacy adjustment matrix enabled");
            ReadMatrix(r, "legacy adjustment matrix");
            ReadString(r);
        }
        doc.IreScaleMode = version > 5 && r.I32("IRE scale mode") != 0;
        doc.GeneratorRange = GeneratorRange(bytes, r.Offset).Range;
        return doc;
    }

    private static (int, List<ChcIndexedColor>) Indexed(List<ChcColor> list) => (list.Count, list.Select((c, i) => new ChcIndexedColor(i, c)).ToList());

    private static double[,] ReadMatrix(Reader r, string what)
    {
        int start = r.Offset;
        if (r.Ascii(8, what + " magic") != MatrixMagic) throw new ChcFormatException("Invalid matrix signature for " + what, start);
        uint v = r.U32(what + " version");
        if (v != 1) throw new ChcFormatException("Unsupported matrix version " + v, start + 8);
        int columns = r.Count(what + " columns", MaxMatrix), rows = r.Count(what + " rows", MaxMatrix);
        if ((long)rows * columns > MaxMatrix) throw new ChcFormatException(what + " dimensions exceed safety limit", start + 12);
        var m = new double[rows, columns];
        for (int c = 0; c < columns; c++)
            for (int row = 0; row < rows; row++) m[row, c] = r.F64(what + " value");
        return m;
    }

    private static void ReadSpectrum(Reader r, bool oldBandwidth)
    {
        int bands = r.Count("spectrum bands", MaxBands);
        r.U32("spectrum minimum wavelength");
        r.U32("spectrum maximum wavelength");
        if (oldBandwidth) r.U32("spectrum bandwidth"); else r.F64("spectrum bandwidth");
        uint v = r.U32("spectrum version");
        if (v != 1) throw new ChcFormatException("Unsupported spectrum version " + v, r.Offset - 4);
        var m = ReadMatrix(r, "spectrum matrix");
        if (m.Length != bands) throw new ChcFormatException("Spectrum band count does not match its matrix", r.Offset);
    }

    private static ChcColor ReadColor(Reader r, string what)
    {
        int start = r.Offset;
        uint v = r.U32(what + " color version");
        if (v is < 1 or > 6) throw new ChcFormatException("Unsupported color version " + v, start);
        var xyz = ReadMatrix(r, what + " XYZ");
        ReadMatrix(r, what + " legacy transform 1");
        ReadMatrix(r, what + " legacy transform 2");
        if (xyz.GetLength(0) != 3 || xyz.GetLength(1) != 1) throw new ChcFormatException(what + " XYZ matrix is not 3x1", start);
        if (v is 2 or 4 or 5 or 6) ReadSpectrum(r, v is 2 or 4);
        if (v is 3 or 4 or 6) r.F64(what + " lux");
        double x = xyz[0, 0], y = xyz[1, 0], z = xyz[2, 0];
        bool valid = x > InvalidLimit && y > InvalidLimit && z > InvalidLimit;
        return new ChcColor(x, y, z, valid);
    }

    private static List<ChcColor> ReadArray(Reader r, string what)
    {
        int n = r.Count(what + " count");
        var list = new List<ChcColor>(n);
        for (int i = 0; i < n; i++) list.Add(ReadColor(r, what + "[" + i + "]"));
        return list;
    }

    private static bool IsMarker(ChcColor c) => c.X == 0.123 && c.Y == 0.456 && c.Z == 0.789;

    private static (int, List<ChcIndexedColor>) ReadSparse(Reader r, string what)
    {
        int declared = r.Count(what + " count");
        var list = new List<ChcIndexedColor>();
        for (int i = 0; i <= declared; i++)
        {
            var c = ReadColor(r, what + " sparse item");
            if (IsMarker(c)) return (declared, list);
            int at = r.Offset;
            uint index = r.U32(what + " sparse index");
            if (index >= declared) throw new ChcFormatException(what + " sparse index is outside declared array", at);
            list.Add(new ChcIndexedColor((int)index, c));
        }
        throw new ChcFormatException(what + " sparse terminator was not found", r.Offset);
    }

    private static string ReadString(Reader r)
    {
        int start = r.Offset;
        long length = r.U8("string length");
        bool unicode = false;
        if (length == 0xff)
        {
            length = r.U16("extended string length");
            if (length == 0xfffe)
            {
                unicode = true;
                length = r.U32("Unicode string length");
            }
            else if (length == 0xffff) length = r.U32("long string length");
        }
        if (length > MaxString) throw new ChcFormatException("String exceeds safety limit", start);
        if (unicode)
        {
            var sb = new StringBuilder((int)length);
            for (int i = 0; i < length; i++) sb.Append((char)r.U16("Unicode character"));
            return sb.ToString();
        }
        if (r.Offset + length > r.Bytes.Length) throw new ChcFormatException("Unexpected end of CHC while reading string contents", r.Offset);
        var text = Encoding.Latin1.GetString(r.Bytes, r.Offset, (int)length);
        r.Offset += (int)length;
        return text;
    }

    private static ChcPreferences ReadPreferences(Reader r, int v)
    {
        var p = new ChcPreferences();
        if (v > 16)
        {
            p.Bt2390BlackStart = r.F64("BT.2390 black start");
            p.Bt2390WhiteStart = r.F64("BT.2390 white start");
            p.Bt2390WhiteStart1 = r.F64("BT.2390 white start 1");
        }
        if (v > 15) p.TargetSystemGamma = r.F64("target system gamma");
        if (v > 14)
        {
            p.MasterMinLuminance = r.F64("master minimum luminance");
            p.MasterMaxLuminance = r.F64("master maximum luminance");
            p.TargetMinLuminance = r.F64("target minimum luminance");
            p.TargetMaxLuminance = r.F64("target maximum luminance");
            p.ContentMaxLuminance = r.F64("content maximum luminance");
            p.FrameAverageMaxLuminance = r.F64("frame average maximum luminance");
            p.UseToneMap = r.I32("use tone map") != 0;
            p.OverrideTargets = r.I32("override targets") != 0;
            p.DiffuseLuminance = r.F64("diffuse luminance");
        }
        if (v > 13) p.NearWhiteClipColumn = r.I32("near-white clipping column");
        if (v > 11)
        {
            p.WhiteTarget = r.I32("white target");
            p.ColorCheckerMode = r.I32("color checker mode");
            p.ColorStandard = r.I32("color standard");
            p.DeltaEFormula = r.I32("Delta E formula");
            p.GrayscaleDeltaE = r.I32("grayscale Delta E");
            p.GrayWorldWeight = r.I32("gray world weight");
            p.GammaOffsetType = r.I32("gamma offset type");
            p.GammaReference = r.F64("gamma reference");
            p.GammaRelative = r.F64("relative gamma");
            p.GammaSplit = r.F64("gamma split");
            p.ManualWhiteX = r.F64("manual white x");
            p.ManualWhiteY = r.F64("manual white y");
            p.UseMeasuredGamma = r.I32("use measured gamma") != 0;
            p.ManualBlueX = r.F64("manual blue x");
            p.ManualRedX = r.F64("manual red x");
            p.ManualGreenX = r.F64("manual green x");
            p.ManualBlueY = r.F64("manual blue y");
            p.ManualRedY = r.F64("manual red y");
            p.ManualGreenY = r.F64("manual green y");
        }
        if (v > 10)
        {
            p.OverrideBlack = r.I32("override black") != 0;
            p.UserBlack = ReadColor(r, "user black");
        }
        return p;
    }

    /// <summary>
    /// The GDI generator's version and its 16-235 flag. The class name sits in the object
    /// stream just before the generator payload (version, screen blanking, then the flag).
    /// </summary>
    private static (string? Range, int Offset) GeneratorRange(byte[] bytes, int start)
    {
        var needle = Encoding.ASCII.GetBytes("CGDIGenerator");
        int at = bytes.AsSpan(Math.Min(start, bytes.Length)).IndexOf(needle);
        if (at < 0) return (null, -1);
        int versionOffset = start + at + needle.Length;
        if (versionOffset + 12 > bytes.Length) return (null, -1);
        int version = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(versionOffset));
        if (version is < 2 or > 6) return (null, -1);
        int rangeOffset = versionOffset + 8;
        int flag = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(rangeOffset));
        return flag is 0 or 1 ? (flag == 1 ? "limited" : "full", rangeOffset) : (null, -1);
    }

    // ---- Writing ----

    private sealed class Writer
    {
        private readonly MemoryStream _s = new();
        private readonly byte[] _b = new byte[8];
        public void U8(int v) => _s.WriteByte((byte)v);
        public void U16(int v) { BinaryPrimitives.WriteUInt16LittleEndian(_b, (ushort)v); _s.Write(_b, 0, 2); }
        public void U32(long v) { BinaryPrimitives.WriteUInt32LittleEndian(_b, (uint)v); _s.Write(_b, 0, 4); }
        public void I32(int v) { BinaryPrimitives.WriteInt32LittleEndian(_b, v); _s.Write(_b, 0, 4); }
        public void F64(double v) { BinaryPrimitives.WriteDoubleLittleEndian(_b, v); _s.Write(_b, 0, 8); }
        public void Ascii(string s) => Raw(Encoding.ASCII.GetBytes(s));
        public void Raw(ReadOnlySpan<byte> b) => _s.Write(b);
        public byte[] ToArray() => _s.ToArray();
    }

    private static void WriteMatrix(Writer w, double[,] m)
    {
        w.Ascii(MatrixMagic);
        w.U32(1);
        w.U32(m.GetLength(1));
        w.U32(m.GetLength(0));
        for (int c = 0; c < m.GetLength(1); c++)
            for (int r = 0; r < m.GetLength(0); r++) w.F64(m[r, c]);
    }

    private static void WriteColor(Writer w, ChcColor? color)
    {
        var c = color is { Valid: true } && double.IsFinite(color.X) && double.IsFinite(color.Y) && double.IsFinite(color.Z) ? color : ChcColor.Invalid;
        w.U32(1);
        WriteMatrix(w, new double[,] { { c.X }, { c.Y }, { c.Z } });
        WriteMatrix(w, new double[3, 3]);
        WriteMatrix(w, new double[3, 3]);
    }

    private static void WriteArray(Writer w, IReadOnlyList<ChcColor> list)
    {
        w.U32(list.Count);
        foreach (var c in list) WriteColor(w, c);
    }

    private static void WriteSparse(Writer w, int declared, IReadOnlyList<ChcIndexedColor> items)
    {
        declared = Math.Max(1, declared);
        w.U32(declared);
        foreach (var item in items)
        {
            if (item.Index < 0 || item.Index >= declared) throw new ArgumentOutOfRangeException(nameof(items), "Sparse color index is outside declared array");
            WriteColor(w, item.Color);
            w.U32(item.Index);
        }
        WriteColor(w, new ChcColor(0.123, 0.456, 0.789));
    }

    private static void WriteString(Writer w, string value)
    {
        var bytes = value.Select(ch => ch <= 255 ? (byte)ch : (byte)'?').ToArray();
        if (bytes.Length < 0xff) w.U8(bytes.Length);
        else if (bytes.Length < 0xfffe) { w.U8(0xff); w.U16(bytes.Length); }
        else { w.U8(0xff); w.U16(0xffff); w.U32(bytes.Length); }
        w.Raw(bytes);
    }

    private static void WritePreferences(Writer w, ChcPreferences p)
    {
        foreach (var v in new[] { p.Bt2390BlackStart, p.Bt2390WhiteStart, p.Bt2390WhiteStart1, p.TargetSystemGamma, p.MasterMinLuminance, p.MasterMaxLuminance,
            p.TargetMinLuminance, p.TargetMaxLuminance, p.ContentMaxLuminance, p.FrameAverageMaxLuminance }) w.F64(v);
        w.I32(p.UseToneMap ? 1 : 0);
        w.I32(p.OverrideTargets ? 1 : 0);
        w.F64(p.DiffuseLuminance);
        w.I32(p.NearWhiteClipColumn);
        foreach (var v in new[] { p.WhiteTarget, p.ColorCheckerMode, p.ColorStandard, p.DeltaEFormula, p.GrayscaleDeltaE, p.GrayWorldWeight, p.GammaOffsetType }) w.I32(v);
        foreach (var v in new[] { p.GammaReference, p.GammaRelative, p.GammaSplit, p.ManualWhiteX, p.ManualWhiteY }) w.F64(v);
        w.I32(p.UseMeasuredGamma ? 1 : 0);
        foreach (var v in new[] { p.ManualBlueX, p.ManualRedX, p.ManualGreenX, p.ManualBlueY, p.ManualRedY, p.ManualGreenY }) w.F64(v);
        w.I32(p.OverrideBlack ? 1 : 0);
        WriteColor(w, p.UserBlack);
    }

    private static List<ChcColor> OrFiveBlank(List<ChcColor> list) => list.Count > 0 ? list : Enumerable.Repeat(ChcColor.Invalid, 5).ToList();

    /// <summary>Writes a v3/v17 document; the result is parsed back before it is returned.</summary>
    public static byte[] Serialize(ChcDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var w = new Writer();
        w.Ascii(FileMagic);
        w.U32(3);
        w.U32(17);
        WritePreferences(w, doc.Preferences);
        WriteArray(w, doc.Grayscale);
        WriteArray(w, OrFiveBlank(doc.NearBlack));
        WriteArray(w, OrFiveBlank(doc.NearWhite));
        foreach (var name in ChcDocument.SaturationNames)
            WriteArray(w, OrFiveBlank(doc.Saturations.TryGetValue(name, out var l) ? l : []));
        WriteSparse(w, doc.ColorCheckerDeclared, doc.ColorChecker);
        WriteSparse(w, doc.ColorCheckerMasterDeclared, doc.ColorCheckerMaster);
        WriteArray(w, doc.Free);
        foreach (var name in ChcDocument.FixedNames) WriteColor(w, doc.Fixed.TryGetValue(name, out var c) ? c : null);
        WriteString(w, doc.Notes.Length > 0 ? doc.Notes : "Calibration by: \r\nDisplay: \r\nNote: \r\n");
        w.I32(doc.IreScaleMode ? 1 : 0);
        var tail = Convert.FromBase64String(TailBase64);
        if (doc.GeneratorRange is { } range)
        {
            var normalized = range.ToLowerInvariant();
            if (normalized is not ("limited" or "full")) throw new ArgumentException("HCFR generator range must be limited or full.", nameof(doc));
            var (_, offset) = GeneratorRange(tail, 0);
            if (offset < 0) throw new InvalidOperationException("The GDI generator range field was not found.");
            BinaryPrimitives.WriteInt32LittleEndian(tail.AsSpan(offset), normalized == "limited" ? 1 : 0);
        }
        w.Raw(tail);
        var bytes = w.ToArray();
        var check = Parse(bytes);
        if (check.MeasurementVersion != 17 || (doc.GeneratorRange is { } g && check.GeneratorRange != g.ToLowerInvariant()))
            throw new InvalidOperationException("The written CHC failed validation.");
        return bytes;
    }
}
