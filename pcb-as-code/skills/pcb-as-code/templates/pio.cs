// PlatformIO and the firmware's test runs: find pio, run a program with its
// output echoed, read pio's RAM/Flash size lines and the test summaries
// (PlatformIO, Unity, "n checks, m failures").
//
// Library file for #:include — types only, no top-level statements. No
// dependencies: fwtest.cs and fwbuild.cs include only this, so a design.cs
// change does not make the firmware's tests and build stale (pins.h does).

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Firmware;

public sealed record Usage(string What, long Used, long Total)
{
    public double Percent => Total == 0 ? 0 : 100.0 * Used / Total;
    public override string ToString() => FormattableString.Invariant($"{What} {Used} of {Total} bytes ({Percent:0.0} %)");
}

public static class Pio
{
    /// pio: $PLATFORMIO_EXE, then PATH, then the installer's virtualenv
    /// (~/.platformio/penv). Null when none is found.
    public static string? Find(string? path = null, string? home = null)
    {
        if (Environment.GetEnvironmentVariable("PLATFORMIO_EXE") is { Length: > 0 } env && File.Exists(env))
            return env;
        var names = OperatingSystem.IsWindows() ? new[] { "pio.exe", "platformio.exe" } : ["pio", "platformio"];
        foreach (var dir in (path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var n in names)
                if (File.Exists(Path.Combine(dir, n)))
                    return Path.Combine(dir, n);
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var bin = Path.Combine(home, ".platformio", "penv", OperatingSystem.IsWindows() ? "Scripts" : "bin");
        return names.Select(n => Path.Combine(bin, n)).FirstOrDefault(File.Exists);
    }

    /// The RAM and Flash lines of `pio run`:
    /// "Flash: [=====     ]  48.5% (used 31816 bytes from 65536 bytes)".
    public static (Usage? Ram, Usage? Flash) ParseSize(string output)
    {
        Usage? Get(string what) =>
            Regex.Matches(output, $@"^{what}:.*?\(used (\d+) bytes from (\d+) bytes\)", RegexOptions.Multiline)
                .LastOrDefault() is { } m
                ? new Usage(what, long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))
                : null;
        return (Get("RAM"), Get("Flash"));
    }

    /// Run a program, echoing its output; returns the exit code and the text.
    public static (int Code, string Output) Run(string exe, IEnumerable<string> args, string cwd)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var sb = new StringBuilder();
        using var p = new Process { StartInfo = psi };
        void Line(string? s)
        {
            if (s is null) return;
            lock (sb) { sb.AppendLine(s); Console.WriteLine(s); }
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.WaitForExit();
        return (p.ExitCode, sb.ToString());
    }
}

/// Test summaries in a test run's output, added up.
public sealed record TestResult(int Summaries, int Tests, int Failures);

public static class TestOutput
{
    /// Reads, from every line that has one:
    ///   PlatformIO: "==== 12 test cases: 1 failed, 11 succeeded in 00:00:02.1 ===="
    ///   Unity:      "12 Tests 1 Failures 0 Ignored"
    ///   plain:      "gpib sim: 210 checks, 0 failures"
    /// `pio test` prints Unity's lines and then its own summary of the same
    /// tests: when a PlatformIO summary is there, only it counts.
    public static TestResult Parse(string output)
    {
        int I(Group g) => int.Parse(g.Value, CultureInfo.InvariantCulture);
        var pio = new TestResult(0, 0, 0);
        var other = new TestResult(0, 0, 0);
        foreach (var line in output.Split('\n'))
        {
            Match m;
            if ((m = Regex.Match(line, @"(\d+) test cases?:(.*)")).Success)
                pio = new(pio.Summaries + 1, pio.Tests + I(m.Groups[1]),
                    pio.Failures + Regex.Matches(m.Groups[2].Value, @"(\d+) (failed|errored)").Sum(f => I(f.Groups[1])));
            else if ((m = Regex.Match(line, @"\b(\d+) Tests (\d+) Failures\b")).Success
                  || (m = Regex.Match(line, @"\b(\d+) checks?, (\d+) failures?\b")).Success)
                other = new(other.Summaries + 1, other.Tests + I(m.Groups[1]), other.Failures + I(m.Groups[2]));
        }
        return pio.Summaries > 0 ? pio : other;
    }
}
