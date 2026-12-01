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
    /// pio: $PLATFORMIO_EXE (or `exe`), then PATH, then the installer's
    /// virtualenv (~/.platformio/penv). Null when none is found.
    public static string? Find(string? path = null, string? home = null, string? exe = null)
    {
        exe ??= Environment.GetEnvironmentVariable("PLATFORMIO_EXE");
        if (exe is { Length: > 0 } && File.Exists(exe))
            return exe;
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
    /// A run of several envs prints one pair per env: the fullest of each
    /// kind is returned, so the budget judges the env closest to its limit.
    public static (Usage? Ram, Usage? Flash) ParseSize(string output)
    {
        Usage? Get(string what) =>
            Regex.Matches(output, $@"^{what}:.*?\(used (\d+) bytes from (\d+) bytes\)", RegexOptions.Multiline)
                .Select(m => new Usage(what, long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)))
                .MaxBy(u => u.Percent);
        return (Get("RAM"), Get("Flash"));
    }

    /// fwbuild's verdict on a `pio run`: a failed build, a missing size line
    /// (after a good build), or flash or RAM over its budget, in percent.
    public static List<string> Judge(int code, string output, double flashMax, double ramMax, TextWriter? log = null)
    {
        var problems = new List<string>();
        if (code != 0)
            problems.Add($"pio run failed (exit {code})");
        var (ram, flash) = ParseSize(output);
        foreach (var (u, max, what) in new[] { (flash, flashMax, "Flash"), (ram, ramMax, "RAM") })
        {
            if (u is null)
            {
                if (code == 0) problems.Add($"no {what} line in pio's output");
                continue;
            }
            log?.WriteLine(FormattableString.Invariant($"{u}, budget {max:0} %"));
            if (u.Percent > max)
                problems.Add(FormattableString.Invariant($"{what} at {u.Percent:0.0} % is over its {max:0} % budget"));
        }
        return problems;
    }

    public const string Missing = "pio not found: install PlatformIO Core with its installer script (pio lands in ~/.platformio/penv), "
        + "or pip install platformio with Python's Scripts folder on PATH, or set PLATFORMIO_EXE";

    /// Run a program, echoing its output (127 when it cannot start).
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
        try { p.Start(); }
        catch (System.ComponentModel.Win32Exception e)   // no such program: a failed run, not a crash
        {
            Line($"{exe}: {e.Message}");
            return (127, sb.ToString());
        }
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
    /// tests: when a PlatformIO summary is there, it gives the count, and the
    /// failures are the larger of its and the Unity lines' (a failure in
    /// another Unity harness still fails). The plain "checks" lines are
    /// another harness's, always added.
    public static TestResult Parse(string output)
    {
        int I(Group g) => int.Parse(g.Value, CultureInfo.InvariantCulture);
        var pio = new TestResult(0, 0, 0);
        var unity = new TestResult(0, 0, 0);
        var plain = new TestResult(0, 0, 0);
        foreach (var line in output.Split('\n'))
        {
            Match m;
            if ((m = Regex.Match(line, @"(\d+) test cases?:(.*)")).Success)
                pio = new(pio.Summaries + 1, pio.Tests + I(m.Groups[1]),
                    pio.Failures + Regex.Matches(m.Groups[2].Value, @"(\d+) (failed|errored)").Sum(f => I(f.Groups[1])));
            else if ((m = Regex.Match(line, @"\b(\d+) Tests (\d+) Failures\b")).Success)
                unity = new(unity.Summaries + 1, unity.Tests + I(m.Groups[1]), unity.Failures + I(m.Groups[2]));
            else if ((m = Regex.Match(line, @"\b(\d+) checks?, (\d+) failures?\b")).Success)
                plain = new(plain.Summaries + 1, plain.Tests + I(m.Groups[1]), plain.Failures + I(m.Groups[2]));
        }
        var first = pio.Summaries > 0 ? pio with { Failures = Math.Max(pio.Failures, unity.Failures) } : unity;
        return new(first.Summaries + plain.Summaries, first.Tests + plain.Tests, first.Failures + plain.Failures);
    }
}
