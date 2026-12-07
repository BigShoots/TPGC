using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tpgc.Meters;

/// <summary>
/// Removes terminal control sequences and carriage returns from spotread output. Text is
/// fed in pieces of any size; a control sequence cut in two by a piece boundary is still
/// removed.
/// </summary>
public sealed class TerminalTextCleaner
{
    private enum State
    {
        Text,
        Escape,
        Sequence,
    }

    private State _state = State.Text;

    /// <summary>Cleans the next piece of output and returns the readable text in it.</summary>
    public string Clean(ReadOnlySpan<char> chunk)
    {
        var result = new StringBuilder(chunk.Length);
        foreach (char c in chunk)
        {
            switch (_state)
            {
                case State.Text:
                    if (c == '\x1b')
                    {
                        _state = State.Escape;
                    }
                    else if (c != '\r')
                    {
                        result.Append(c);
                    }

                    break;

                case State.Escape:
                    if (c == '[')
                    {
                        _state = State.Sequence;
                    }
                    else
                    {
                        _state = State.Text;
                        if (c == '\x1b')
                        {
                            _state = State.Escape;
                        }
                        else if (c != '\r')
                        {
                            result.Append(c);
                        }
                    }

                    break;

                case State.Sequence:
                    // Parameter and intermediate bytes continue the sequence; any other byte ends it.
                    if (c < 0x20 || c > 0x3f)
                    {
                        _state = State.Text;
                        if (c < 0x40 || c > 0x7e)
                        {
                            if (c != '\r')
                            {
                                result.Append(c);
                            }
                        }
                    }

                    break;
            }
        }

        return result.ToString();
    }

    /// <summary>Cleans a complete piece of text in one call.</summary>
    public static string CleanAll(string text) => new TerminalTextCleaner().Clean(text);
}

/// <summary>The fixed pieces of text spotread prints and the tests applied to its output.</summary>
public static partial class SpotreadPrompts
{
    /// <summary>End of the prompt spotread prints when it is ready for a reading.</summary>
    public const string Ready = "to take a reading:";

    /// <summary>Start of every result line.</summary>
    public const string ResultMarker = "Result is XYZ:";

    /// <summary>Start of every failed-reading line.</summary>
    public const string ReadFailed = "Spot read failed";

    /// <summary>The failed-reading line for a communication fault.</summary>
    public const string CommunicationProblem = "Spot read failed due to communication problem";

    /// <summary>End of the prompt that asks whether to give up or try again.</summary>
    public const string RetryOrQuit = "any other key to retry:";

    /// <summary>
    /// Sent after every key. With ARGYLL_NOT_INTERACTIVE set, ArgyllCMS reads a line from
    /// standard input and uses its first character as the key.
    /// </summary>
    public const string KeyTerminator = "\n";

    /// <summary>Key that starts a reading or continues past a prompt.</summary>
    public const string ContinueKey = " ";

    /// <summary>Key that asks spotread to end.</summary>
    public const string QuitKey = "Q";

    /// <summary>Key that asks spotread to calibrate the instrument.</summary>
    public const string CalibrateKey = "k";

    /// <summary>True when the text asks for a white patch to measure the display refresh rate.</summary>
    public static bool IsRefreshCalibration(string text) => RefreshCalibrationRegex().IsMatch(text);

    /// <summary>True when the text asks for the sensor to be covered for a dark calibration.</summary>
    public static bool IsDarkCalibration(string text) => DarkCalibrationRegex().IsMatch(text);

    /// <summary>
    /// True when the text asks for a calibration on the instrument's reference tile. Prompts
    /// about the display refresh rate are not counted.
    /// </summary>
    public static bool IsReferenceCalibration(string text)
    {
        if (RefreshExclusionRegex().IsMatch(text))
        {
            return false;
        }

        return ReferenceCalibrationRegex().IsMatch(text);
    }

    /// <summary>True when the text reports that the instrument could not be reached.</summary>
    public static bool IsInstrumentFailure(string text) => InstrumentFailureRegex().IsMatch(text);

    /// <summary>True when the text reports that no instrument is connected.</summary>
    public static bool IsInstrumentMissing(string text) => InstrumentMissingRegex().IsMatch(text);

    /// <summary>True when the text reports that another program holds the instrument.</summary>
    public static bool IsInstrumentBusy(string text) => InstrumentBusyRegex().IsMatch(text);

    /// <summary>True when the text reports that the instrument rejected the requested settings.</summary>
    public static bool IsUnsupportedMode(string text) => UnsupportedModeRegex().IsMatch(text);

    /// <summary>True when the text reports a failed calibration.</summary>
    public static bool IsCalibrationFailure(string text) => CalibrationFailureRegex().IsMatch(text);

    [GeneratedRegex(@"calibrate\s+refresh|refresh\s+frequency|80%\s*(or\s+greater\s+)?white\s+test\s+patch", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RefreshCalibrationRegex();

    [GeneratedRegex(@"place cap on the instrument|place on a dark surface", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DarkCalibrationRegex();

    [GeneratedRegex(@"calibrate\s+refresh|refresh\s+(rate|frequency)|80%\s+or\s+greater", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RefreshExclusionRegex();

    [GeneratedRegex(@"white[\s-]+reference|calibration[\s-]+tile|place cap|dark surface|needs\s+a\s+calibration|spot read needs a calibration|calibration retry with correct setup", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceCalibrationRegex();

    [GeneratedRegex(@"Communications failure|Instrument initialisation failed|No device found|instrument is not connected", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstrumentFailureRegex();

    [GeneratedRegex(@"No device found|instrument is not connected", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstrumentMissingRegex();

    [GeneratedRegex(@"did not claim interface|device or resource busy|access is denied|already in use|port is busy|is busy", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstrumentBusyRegex();

    [GeneratedRegex(@"doesn't have|does not support|instrument doesn't support|Display/calibration type ignored|no suitable|not supported|Colorimeter Calibration Spectral Sample|usage:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnsupportedModeRegex();

    [GeneratedRegex(@"calibration failed|reading is too low", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CalibrationFailureRegex();
}

/// <summary>One result line printed by spotread.</summary>
/// <param name="X">CIE X.</param>
/// <param name="Y">CIE Y in cd/m².</param>
/// <param name="Z">CIE Z.</param>
/// <param name="Luminance">Luminance from the Yxy part of the line, or Y when the line has none.</param>
/// <param name="x">Chromaticity x.</param>
/// <param name="y">Chromaticity y.</param>
/// <param name="Cct">Correlated colour temperature in kelvin, or 0.</param>
public sealed record SpotreadResult(double X, double Y, double Z, double Luminance, double x, double y, int Cct);

/// <summary>Finds and reads result lines in spotread output.</summary>
public static partial class SpotreadResultParser
{
    private const string Number = @"[+-]?(?:(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?|inf(?:inity)?|nan)";

    /// <summary>
    /// Reads the last result line in the text. Control sequences and carriage returns are
    /// removed first.
    /// </summary>
    /// <exception cref="FormatException">There is no complete result line, or a value is not a finite number.</exception>
    public static SpotreadResult ParseLast(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string clean = TerminalTextCleaner.CleanAll(text);
        MatchCollection matches = ResultRegex().Matches(clean);
        if (matches.Count == 0)
        {
            throw new FormatException("No complete spotread result was found.");
        }

        return FromMatch(matches[^1]);
    }

    /// <summary>
    /// Reads the last result line that is known to be complete, meaning a line break follows
    /// it. Use this on output that is still arriving, so a number cut in two is never read.
    /// The text must already be clean.
    /// </summary>
    /// <param name="cleanText">Output with control sequences removed.</param>
    /// <param name="result">The result, when one was found.</param>
    /// <param name="end">Position just after the result line.</param>
    /// <exception cref="FormatException">A value in the line is not a finite number.</exception>
    public static bool TryParseLastComplete(string cleanText, out SpotreadResult? result, out int end)
    {
        result = null;
        end = 0;
        MatchCollection matches = ResultRegex().Matches(cleanText);
        for (int i = matches.Count - 1; i >= 0; i--)
        {
            Match match = matches[i];
            int lineEnd = cleanText.IndexOf('\n', match.Index);
            if (lineEnd < 0)
            {
                continue;
            }

            // Match again inside the complete line so the optional Yxy part is not lost.
            Match whole = ResultRegex().Match(cleanText, match.Index, lineEnd - match.Index);
            if (!whole.Success)
            {
                continue;
            }

            result = FromMatch(whole);
            end = lineEnd + 1;
            return true;
        }

        return false;
    }

    private static SpotreadResult FromMatch(Match match)
    {
        double X = Finite(match.Groups[1].Value, "X");
        double Y = Finite(match.Groups[2].Value, "Y");
        double Z = Finite(match.Groups[3].Value, "Z");
        if (!match.Groups[4].Success)
        {
            MeterRecord derived = MeterAveraging.Derive(X, Y, Z);
            return new SpotreadResult(X, Y, Z, derived.Luminance, derived.x, derived.y, derived.Cct);
        }

        double luminance = Finite(match.Groups[4].Value, "luminance");
        // Chromaticity is undefined at zero light. Some instruments print NaN for x and y
        // alongside valid zero XYZ and luminance. Use the same result as a zero XYZ-only line.
        if (X == 0 && Y == 0 && Z == 0 && luminance == 0)
            return new SpotreadResult(X, Y, Z, luminance, 0, 0, 0);

        double x = Finite(match.Groups[5].Value, "x");
        double y = Finite(match.Groups[6].Value, "y");
        return new SpotreadResult(X, Y, Z, luminance, x, y, MeterAveraging.CctFromXy(x, y));
    }

    private static double Finite(string text, string name)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
        {
            throw new FormatException($"{name} is not a finite number.");
        }

        return value;
    }

    [GeneratedRegex(
        @"Result is XYZ:\s*(" + Number + @")\s+(" + Number + @")\s+(" + Number + @")(?:\s*,\s*Yxy:\s*(" + Number + @")\s+(" + Number + @")\s+(" + Number + @"))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResultRegex();
}
