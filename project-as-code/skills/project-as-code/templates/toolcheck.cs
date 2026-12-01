// The tools an as-code hardware project needs, each found, run for its
// version and judged against the minimum the skills were proven with.
//
//   Versions   the first version number in a tool's output; Java's major
//   Probe      run a program (null when it cannot start), find one on PATH
//   Checks     one check per tool, grouped by the skill areas that need it
//
// Library file for #:include — types only, no top-level statements. No
// dependencies, so the doctor runs before any project exists.

using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Doctor;

/// One tool's verdict: Ok, what was found (or why not), and how to fix it.
public sealed record Result(string Tool, bool Ok, string Detail, string? Fix = null)
{
    public override string ToString() => Ok ? $"ok       {Tool}: {Detail}" : $"MISSING  {Tool}: {Detail}\n         fix: {Fix}";
}

public static class Versions
{
    /// The first dotted number: "git version 2.47.1.windows.2" -> 2.47.1,
    /// "PlatformIO Core, version 6.1.18" -> 6.1.18.
    public static Version? Parse(string? text)
    {
        var m = Regex.Match(text ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?");
        return m.Success
            ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0)
            : null;
    }

    /// `java -version`'s major: "openjdk version \"25.0.4\"" -> 25,
    /// "java version \"1.8.0_431\"" -> 8.
    public static int? JavaMajor(string? text)
    {
        var m = Regex.Match(text ?? "", "version \"(\\d+)(?:\\.(\\d+))?");
        if (!m.Success) return null;
        int major = int.Parse(m.Groups[1].Value);
        return major == 1 && m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : major;
    }
}

public static class Probe
{
    /// Run a program and return its exit code and output (stdout + stderr);
    /// null when it cannot start (not installed) or runs past the timeout.
    public static (int Code, string Output)? Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(60_000))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }
            return (p.ExitCode, o.Result + e.Result);
        }
        catch (Win32Exception) { return null; }
        catch (FileNotFoundException) { return null; }
    }

    /// `name` (or name.exe on Windows) in a folder of `path`, else null.
    public static string? OnPath(string name, string? path = null)
    {
        var names = OperatingSystem.IsWindows() && !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? new[] { name + ".exe", name } : [name];
        foreach (var dir in (path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var n in names)
                if (File.Exists(Path.Combine(dir, n)))
                    return Path.Combine(dir, n);
        return null;
    }
}

public static class Checks
{
    /// The areas a project can need; dotnet and git are always checked.
    public static readonly IReadOnlyDictionary<string, string> Areas = new Dictionary<string, string>
    {
        ["pcb"] = "pcb-as-code: KiCad 10, Java 17+, FreeRouting",
        ["fw"] = "firmware-as-code: PlatformIO",
        ["case"] = "3dpart-as-code: Python 3.12",
        ["sim"] = "micro-cap: Micro-Cap 12",
        ["visa"] = "visa: a VISA library",
    };

    public static List<Func<Result>> For(IEnumerable<string> needs)
    {
        var set = needs.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknown = set.Where(n => !Areas.ContainsKey(n)).ToList();
        if (unknown.Count > 0)
            throw new ArgumentException($"unknown area {string.Join(", ", unknown)}: one of {string.Join(", ", Areas.Keys)}");
        var list = new List<Func<Result>> { Dotnet, Git };
        if (set.Contains("pcb")) list.AddRange([KicadCli, Java, FreeRouting]);
        if (set.Contains("fw")) list.Add(Pio);
        if (set.Contains("case")) list.Add(Python);
        if (set.Contains("sim")) list.Add(MicroCap);
        if (set.Contains("visa")) list.Add(Visa);
        return list;
    }

    /// The verdict on a version found (or not) against a minimum.
    public static Result Judge(string tool, Version? found, Version min, string fix, string? where = null) =>
        found is null ? new Result(tool, false, "not found" + (where is null ? "" : $" ({where})"), fix)
        : found < min ? new Result(tool, false, $"{found} is older than {min}", fix)
        : new Result(tool, true, $"{found}" + (where is null ? "" : $" ({where})"));

    static string Env(string name, string fallback) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

    public static Result Dotnet() => Judge(".NET SDK", Versions.Parse(Probe.Run("dotnet", "--version")?.Output),
        new Version(10, 0, 300), "install the .NET 10 SDK, 10.0.300 or newer (#:include needs it): https://dotnet.microsoft.com/download/dotnet/10.0");

    public static Result Git() => Judge("git", Versions.Parse(Probe.Run("git", "--version")?.Output),
        new Version(2, 30), "install Git: https://git-scm.com/downloads");

    public const string DefaultKicadCli = @"C:\Program Files\KiCad\10.0\bin\kicad-cli.exe";
    public const string DefaultJava = @"C:\tools\jdk-25.0.4.1+1-jre\bin\java.exe";
    public const string DefaultJar = @"C:\tools\freerouting-1.4.5.1\freerouting-1.4.5.1.jar";
    public const string DefaultMicroCap = @"C:\MC12\mc12_64.exe";

    public static Result KicadCli()
    {
        var exe = Env("KICAD_CLI", DefaultKicadCli);
        return Judge("kicad-cli", Versions.Parse(Probe.Run(exe, "version")?.Output), new Version(10, 0),
            "install KiCad 10: https://www.kicad.org/download/ (or set KICAD_CLI to its kicad-cli)", exe);
    }

    /// FreeRouting's Java: the path specctra.cs defaults to, else java on PATH.
    public static Result Java()
    {
        var exe = File.Exists(DefaultJava) ? DefaultJava : Probe.OnPath("java") ?? DefaultJava;
        var major = Versions.JavaMajor(Probe.Run(exe, "-version")?.Output);
        return Judge("Java (FreeRouting)", major is { } m ? new Version(m, 0) : null, new Version(17, 0),
            $"install a Java 17+ runtime (Adoptium Temurin JRE, https://adoptium.net) at {Path.GetDirectoryName(Path.GetDirectoryName(DefaultJava))}, or pass java: to FreeRouting.Route", exe);
    }

    public static Result FreeRouting()
    {
        var jar = Env("FREEROUTING_JAR", DefaultJar);
        return File.Exists(jar)
            ? new Result("FreeRouting", true, jar)
            : new Result("FreeRouting", false, $"not found ({jar})",
                "download freerouting-1.4.5.1.jar from https://github.com/freerouting/freerouting/releases/tag/v1.4.5.1 into " + Path.GetDirectoryName(DefaultJar));
    }

    /// pio: PLATFORMIO_EXE, PATH, then the installer's virtualenv.
    public static Result Pio()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var penv = Path.Combine(home, ".platformio", "penv", OperatingSystem.IsWindows() ? "Scripts" : "bin", OperatingSystem.IsWindows() ? "pio.exe" : "pio");
        var exe = Env("PLATFORMIO_EXE", "") is { Length: > 0 } e ? e : Probe.OnPath("pio") ?? penv;
        return Judge("PlatformIO", Versions.Parse(Probe.Run(exe, "--version")?.Output), new Version(6, 1),
            "install PlatformIO Core: pip install platformio (or the installer script, https://docs.platformio.org/en/latest/core/installation/)", exe);
    }

    public static Result Python()
    {
        if (Env("PAC_PYTHON", "") is { Length: > 0 } pac)
            return Judge("Python 3.12", Versions.Parse(Probe.Run(pac, "--version")?.Output), new Version(3, 12), "PAC_PYTHON points at a missing or old Python", pac);
        var run = OperatingSystem.IsWindows() ? Probe.Run("py", "-3.12", "--version") : Probe.Run("python3.12", "--version");
        var v = run is { Code: 0 } r ? Versions.Parse(r.Output) : null;
        return Judge("Python 3.12", v is { Major: 3, Minor: 12 } ? v : null, new Version(3, 12),
            "install Python 3.12 (build123d's tested version): https://www.python.org/downloads/ (the py launcher finds it as py -3.12)");
    }

    public static Result MicroCap()
    {
        var exe = Env("MC12_EXE", DefaultMicroCap);
        return File.Exists(exe)
            ? new Result("Micro-Cap 12", true, exe)
            : new Result("Micro-Cap 12", false, $"not found ({exe})",
                "install Micro-Cap 12 (free, Spectrum Software) into C:\\MC12, or set MC12_EXE");
    }

    public static Result Visa()
    {
        var dll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "visa64.dll");
        return File.Exists(dll)
            ? new Result("VISA", true, dll)
            : new Result("VISA", false, "no visa64.dll",
                "install a VISA library: Keysight IO Libraries Suite or NI-VISA");
    }
}
