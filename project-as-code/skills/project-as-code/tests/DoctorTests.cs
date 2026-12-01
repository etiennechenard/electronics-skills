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
    }

    [Fact]
    public void For_alwaysDotnetAndGit_thenEachArea()
    {
        Assert.Equal(2, Checks.For([]).Count);
        Assert.Equal(5, Checks.For(["pcb"]).Count);
        Assert.Equal(9, Checks.For(Checks.Areas.Keys).Count);
        Assert.Throws<ArgumentException>(() => Checks.For(["pcb", "laser"]));
    }

    [Fact]
    public void OnPath_findsAProgramInAFolderOfThePath()
    {
        var name = OperatingSystem.IsWindows() ? "tool.exe" : "tool";
        Assert.Null(Probe.OnPath("tool", _dir));
        File.WriteAllText(Path.Combine(_dir, name), "");
        Assert.Equal(Path.Combine(_dir, name), Probe.OnPath("tool", _dir));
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
