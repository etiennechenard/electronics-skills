// The tools an as-code hardware project needs, each found, run for its
// version and judged against its hard minimum (what the skills cannot run
// without). The version the skills were tested with is a recommendation:
// a different one passes, its line naming the tested one.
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
    public static readonly IReadOnlyDictionary<string, string> Areas = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["pcb"] = "pcb-as-code: KiCad 10, Java, FreeRouting",
        ["fw"] = "firmware-as-code: PlatformIO, a host C/C++ compiler",
        ["case"] = "3dpart-as-code: Python 3.10+ (3.12 tested)",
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
        if (set.Contains("fw")) list.AddRange([Pio, HostCompiler]);
        if (set.Contains("case")) list.Add(Python);
        if (set.Contains("sim")) list.Add(MicroCap);
        if (set.Contains("visa")) list.Add(Visa);
        return list;
    }

    /// The verdict on a version found (or not) against a hard minimum; a
    /// version other than the tested one passes with a note.
    public static Result Judge(string tool, Version? found, Version min, string fix, string? where = null, Version? tested = null) =>
        found is null ? new Result(tool, false, "not found" + (where is null ? "" : $" ({where})"), fix)
        : found < min ? new Result(tool, false, $"{found} is older than {min}", fix)
        : new Result(tool, true, $"{found}" + (where is null ? "" : $" ({where})")
            + (tested is not null && found != tested ? $", tested with {tested}" : ""));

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
            "install KiCad 10 or newer: https://www.kicad.org/download/ (or set KICAD_CLI to its kicad-cli)", exe, new Version(10, 0, 7));
    }

    /// FreeRouting's Java, found the way specctra.cs's FreeRouting.Java()
    /// finds it: FREEROUTING_JAVA, the default install, then java on PATH.
    public static Result Java()
    {
        var exe = Env("FREEROUTING_JAVA", "") is { Length: > 0 } e ? e
            : File.Exists(DefaultJava) ? DefaultJava : Probe.OnPath("java") ?? DefaultJava;
        if (Env("FREEROUTING_JAVA", "") is { Length: > 0 } && !File.Exists(exe))   // specctra.cs takes the file itself
            return new Result("Java (FreeRouting)", false, $"FREEROUTING_JAVA: no such file ({exe})",
                "set FREEROUTING_JAVA to the full path of the java your FreeRouting needs (17+; 2.5 needs 25)");
        var major = Versions.JavaMajor(Probe.Run(exe, "-version")?.Output);
        return Judge("Java (FreeRouting)", major is { } m ? new Version(m, 0) : null, new Version(17, 0),
            "install a Java runtime, 17 or newer, the one your FreeRouting release names (2.5 needs 25; Adoptium Temurin JRE, https://adoptium.net) on PATH, or set FREEROUTING_JAVA to its java", exe);
    }

    public static Result FreeRouting()
    {
        var jar = Env("FREEROUTING_JAR", DefaultJar);
        return File.Exists(jar)
            ? new Result("FreeRouting", true, jar + (Path.GetFileName(jar).Contains("1.4.5.1") ? "" : ", tested with 1.4.5.1"))
            : new Result("FreeRouting", false, $"not found ({jar})",
                "download a FreeRouting release jar (1.4.5.1 is the tested one: https://github.com/freerouting/freerouting/releases/tag/v1.4.5.1) into "
                + Path.GetDirectoryName(DefaultJar) + ", or set FREEROUTING_JAR to the one you use");
    }

    /// pio, found the way pio.cs's Pio.Find finds it: PLATFORMIO_EXE when
    /// that file exists, PATH, then the installer's virtualenv.
    public static Result Pio()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var penv = Path.Combine(home, ".platformio", "penv", OperatingSystem.IsWindows() ? "Scripts" : "bin", OperatingSystem.IsWindows() ? "pio.exe" : "pio");
        var exe = Env("PLATFORMIO_EXE", "") is { Length: > 0 } e && File.Exists(e) ? e : OnPathPio() ?? penv;
        return Judge("PlatformIO", Versions.Parse(Probe.Run(exe, "--version")?.Output), new Version(6, 1),
            "install PlatformIO Core with its installer script (it puts pio in ~/.platformio/penv, where the tools look): https://docs.platformio.org/en/latest/core/installation/ ; pip install platformio works when Python's Scripts folder is on PATH; or set PLATFORMIO_EXE to pio", exe);
    }

    // both names in each PATH folder in turn, as Pio.Find looks
    static string? OnPathPio() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Probe.OnPath("pio", d) ?? Probe.OnPath("platformio", d)).FirstOrDefault(x => x is not null);

    /// The host compiler `pio test -e native` builds the tests with.
    public static Result HostCompiler()
    {
        var exe = Probe.OnPath("gcc") ?? Probe.OnPath("clang");
        return Judge("C/C++ host compiler", exe is null ? null : Versions.Parse(Probe.Run(exe, "--version")?.Output), new Version(4, 0),
            "install gcc or clang on PATH for the native tests (Windows: MSYS2's mingw-w64 gcc, https://www.msys2.org/)", exe);
    }

    /// build123d's floor; the skills were tested on 3.12, the venv's default
    /// (PAC_PYTHON_VERSION picks another, as mech.cs's Python.Ensure reads it).
    static readonly Version PythonMin = new(3, 10), PythonTested = new(3, 12);

    // the tested X.Y, as a note when the found Python is another
    static Version? PythonNote(Version? v) => v is null || v.Major == PythonTested.Major && v.Minor == PythonTested.Minor ? null : PythonTested;

    public static Result Python()
    {
        if (Env("PAC_PYTHON", "") is { Length: > 0 } pac)
        {
            if (!Path.IsPathRooted(pac))   // the mech tests run from their output folder
                return new Result("Python", false, $"PAC_PYTHON: not an absolute path ({pac})",
                    "set PAC_PYTHON to the full path of a python (mech/.venv/Scripts/python.exe)");
            if (File.Exists(pac))
            {
                var pv = Versions.Parse(Probe.Run(pac, "--version")?.Output);
                return Judge("Python", pv, PythonMin,
                    $"PAC_PYTHON points at a Python that does not run or is older than {PythonMin}", pac, PythonNote(pv));
            }
            // this project's own venv, not made yet: the first build makes it from
            // the PAC_PYTHON_VERSION Python, so that Python is what is judged below
            var own = Path.GetFullPath(OperatingSystem.IsWindows() ? "mech/.venv/Scripts/python.exe" : "mech/.venv/bin/python");
            if (!string.Equals(Path.GetFullPath(pac), own, StringComparison.OrdinalIgnoreCase))
                return new Result("Python", false, $"PAC_PYTHON: no such file ({pac})",
                    "point PAC_PYTHON at a python that has build123d, or at mech/.venv's python (the first build creates it)");
        }
        var want = Env("PAC_PYTHON_VERSION", "3.12");
        var run = OperatingSystem.IsWindows() ? Probe.Run("py", "-" + want, "--version") : Probe.Run("python" + want, "--version");
        var v = run is { Code: 0 } r ? Versions.Parse(r.Output) : null;
        var found = v is not null && $"{v.Major}.{v.Minor}" == want ? v : null;
        return Judge("Python", found, PythonMin,
            $"install Python {want} (3.12 is build123d's tested version; its wheels lag new releases): https://www.python.org/downloads/ "
            + "(the py launcher finds it as py -X.Y); or set PAC_PYTHON_VERSION to the X.Y you have, or PAC_PYTHON to a python that has build123d",
            OperatingSystem.IsWindows() ? "py -" + want : "python" + want, PythonNote(found));
    }

    public static Result MicroCap()
    {
        var exe = Env("MC12_EXE", DefaultMicroCap);
        return File.Exists(exe)
            ? new Result("Micro-Cap 12", true, exe)
            : new Result("Micro-Cap 12", false, $"not found ({exe})",
                "install Micro-Cap 12 (free, Spectrum Software) into C:\\MC12, or set MC12_EXE");
    }

    /// visa64.dll where the loader finds it: System32, then PATH.
    public static Result Visa()
    {
        var sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "visa64.dll");
        var dll = File.Exists(sys) ? sys : Probe.OnPath("visa64.dll");
        return dll is not null
            ? new Result("VISA", true, dll)
            : new Result("VISA", false, "no visa64.dll in System32 or on PATH",
                "install a VISA library: Keysight IO Libraries Suite or NI-VISA");
    }
}
