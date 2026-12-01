using System.Diagnostics;
using Doctor;
using Xunit;

namespace ProjectAsCode.Tests;

/// toolcheck.cs and doctor.cs: version parsing, the verdicts, the areas,
/// and a live run of the doctor.
public class DoctorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "projectascode-" + Guid.NewGuid().ToString("N")[..8]);

    public DoctorTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("10.0.401", "10.0.401")]
    [InlineData("git version 2.47.1.windows.2", "2.47.1")]
    [InlineData("10.0.7", "10.0.7")]
    [InlineData("Python 3.12.7", "3.12.7")]
    [InlineData("PlatformIO Core, version 6.1.18", "6.1.18")]
    public void Parse_takesTheFirstDottedNumber(string output, string version) =>
        Assert.Equal(Version.Parse(version), Versions.Parse(output));

    [Fact]
    public void Parse_nullWithNoNumber() => Assert.Null(Versions.Parse("command not found"));

    [Theory]
    [InlineData("openjdk version \"25.0.4\" 2025-10-21\nOpenJDK Runtime Environment Temurin-25.0.4+1", 25)]
    [InlineData("openjdk version \"17\" 2021-09-14", 17)]
    [InlineData("java version \"1.8.0_431\"", 8)]
    public void JavaMajor_readsTheMajor(string output, int major) => Assert.Equal(major, Versions.JavaMajor(output));

    [Fact]
    public void Judge_missingOldAndOk()
    {
        var min = new Version(10, 0, 300);
        Assert.False(Checks.Judge("x", null, min, "fix it").Ok);
        var old = Checks.Judge("x", new Version(10, 0, 100), min, "fix it");
        Assert.False(old.Ok);
        Assert.Contains("older than 10.0.300", old.Detail);
        Assert.Contains("fix: fix it", old.ToString());
        Assert.True(Checks.Judge("x", new Version(10, 0, 401), min, "fix it").Ok);
        // a version other than the tested one passes, naming the tested one
        var newer = Checks.Judge("x", new Version(10, 0, 9), new Version(10, 0), "fix it", tested: new Version(10, 0, 7));
        Assert.True(newer.Ok);
        Assert.Contains("tested with 10.0.7", newer.Detail);
        Assert.DoesNotContain("tested", Checks.Judge("x", new Version(10, 0, 7), new Version(10, 0), "fix it", tested: new Version(10, 0, 7)).Detail);
    }

    [Fact]
    public void For_alwaysDotnetAndGit_thenEachArea()
    {
        Assert.Equal(2, Checks.For([]).Count);
        Assert.Equal(5, Checks.For(["pcb"]).Count);
        Assert.Equal(10, Checks.For(Checks.Areas.Keys).Count);
        Assert.Throws<ArgumentException>(() => Checks.For(["pcb", "laser"]));
        Assert.Equal(5, Checks.For(["PCB"]).Count);
    }

    [Fact]
    public void OnPath_findsAProgramInAFolderOfThePath()
    {
        var name = OperatingSystem.IsWindows() ? "tool.exe" : "tool";
        Assert.Null(Probe.OnPath("tool", _dir));
        File.WriteAllText(Path.Combine(_dir, name), "");
        Assert.Equal(Path.Combine(_dir, name), Probe.OnPath("tool", _dir));
    }

    /// The overrides the skills' tools read: a file named by the variable is
    /// what the doctor judges (the tests in one class run one at a time).
    [Fact]
    public void Overrides_theVariableNamesTheTool()
    {
        var jar = Path.Combine(_dir, "fr.jar");
        var mc = Path.Combine(_dir, "mc12.exe");
        File.WriteAllText(jar, "");
        File.WriteAllText(mc, "");
        var saved = (Environment.GetEnvironmentVariable("FREEROUTING_JAR"), Environment.GetEnvironmentVariable("MC12_EXE"),
            Environment.GetEnvironmentVariable("FREEROUTING_JAVA"), Environment.GetEnvironmentVariable("KICAD_CLI"),
            Environment.GetEnvironmentVariable("PAC_PYTHON"), Environment.GetEnvironmentVariable("PLATFORMIO_EXE"));
        try
        {
            Environment.SetEnvironmentVariable("FREEROUTING_JAR", jar);
            Environment.SetEnvironmentVariable("MC12_EXE", mc);
            Environment.SetEnvironmentVariable("FREEROUTING_JAVA", Path.Combine(_dir, "no-java.exe"));
            Assert.Equal(new Result("FreeRouting", true, jar + ", tested with 1.4.5.1"), Checks.FreeRouting());   // another jar passes, with a note
            Assert.Equal(new Result("Micro-Cap 12", true, mc), Checks.MicroCap());
            var wrong = Checks.Java();   // the variable wins over the default and PATH, even when it is wrong
            Assert.False(wrong.Ok);
            Assert.Contains("no-java.exe", wrong.Detail);
            Environment.SetEnvironmentVariable("MC12_EXE", Path.Combine(_dir, "gone.exe"));
            Assert.Contains("set MC12_EXE", Checks.MicroCap().Fix);
            Environment.SetEnvironmentVariable("KICAD_CLI", Path.Combine(_dir, "no-kicad-cli.exe"));
            Assert.Contains("no-kicad-cli.exe", Checks.KicadCli().Detail);
            Environment.SetEnvironmentVariable("PAC_PYTHON", Path.Combine(_dir, "no-python.exe"));
            Assert.Contains("no-python.exe", Checks.Python().Detail);
            Environment.SetEnvironmentVariable("PAC_PYTHON", Path.GetFullPath(OperatingSystem.IsWindows()
                ? "mech/.venv/Scripts/python.exe" : "mech/.venv/bin/python"));   // the project's venv, before the first build
            Assert.DoesNotContain("no such file", Checks.Python().Detail);
            Environment.SetEnvironmentVariable("PAC_PYTHON", "python");   // relative: the tests could not find it
            Assert.Contains("absolute", Checks.Python().Detail);
            var java = Path.Combine(_dir, "my-java.exe");
            File.WriteAllText(java, "");
            Environment.SetEnvironmentVariable("FREEROUTING_JAVA", java);   // an existing file is the one judged
            Assert.Contains("my-java.exe", Checks.Java().Detail);
            var pio = Path.Combine(_dir, "my-pio.exe");
            File.WriteAllText(pio, "");
            Environment.SetEnvironmentVariable("PLATFORMIO_EXE", pio);   // an existing file wins over PATH
            Assert.Contains("my-pio.exe", Checks.Pio().Detail);
            Environment.SetEnvironmentVariable("PLATFORMIO_EXE", Path.Combine(_dir, "gone-pio.exe"));   // a missing one is skipped
            Assert.DoesNotContain("gone-pio.exe", Checks.Pio().Detail);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FREEROUTING_JAR", saved.Item1);
            Environment.SetEnvironmentVariable("MC12_EXE", saved.Item2);
            Environment.SetEnvironmentVariable("FREEROUTING_JAVA", saved.Item3);
            Environment.SetEnvironmentVariable("KICAD_CLI", saved.Item4);
            Environment.SetEnvironmentVariable("PAC_PYTHON", saved.Item5);
            Environment.SetEnvironmentVariable("PLATFORMIO_EXE", saved.Item6);
        }
    }

    [Fact]
    public void Run_nullForAProgramThatIsNotThere() =>
        Assert.Null(Probe.Run(Path.Combine(_dir, "no-such-tool.exe"), "--version"));

    [Fact]
    public void Dotnet_isFoundOnThisMachine() => Assert.True(Checks.Dotnet().Ok, Checks.Dotnet().ToString());

    [Fact]
    public async Task Doctor_printsOneLinePerToolAndTheProblemCount()
    {
        var doctor = FindUp("templates", "doctor.cs");
        Assert.NotNull(doctor);
        var (rc, stdout, _) = await Run(doctor!);
        Assert.True(rc is 0 or 1, stdout);
        Assert.Contains(".NET SDK", stdout);
        Assert.Contains("git", stdout);
        Assert.Matches(@"DOCTOR PROBLEMS: \d+", stdout);
        (rc, _, var stderr) = await Run(doctor!, "--need", "laser");
        Assert.Equal(2, rc);
        Assert.Contains("unknown area laser", stderr);
    }

    /// The brief's format is shared with pcb-as-code and 3dpart-as-code: in
    /// the repository, this skill's copy must match shared/brief.md.
    [Fact]
    public void TheBriefMatchesShared()
    {
        var shared = FindUp("shared", "brief.md");
        var copy = FindUp("references", "brief.md");
        if (shared is null || copy is null)
            return;
        Assert.True(File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(shared)),
            $"{copy} differs from {shared}: edit shared/ and copy it out");
    }

    private static async Task<(int Rc, string Stdout, string Stderr)> Run(string tool, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add("run");
        psi.ArgumentList.Add(tool);
        if (args.Length > 0) psi.ArgumentList.Add("--");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, await o, await e);
    }

    private static string? FindUp(string dir, string file)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, dir, file);
            if (File.Exists(p))
                return p;
        }
        return null;
    }
}
