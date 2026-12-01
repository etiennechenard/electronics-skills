using Xunit;

namespace Pipeline.Tests;

/// The files both pipeline skills ship are copies of electronics-skills/shared/;
/// in the repository, each copy must match the canonical one byte for byte.
/// In a project (no shared/ above) or an installed plugin there is nothing
/// to compare, and the test passes.
public class SharedCopyTests
{
    [Theory]
    [InlineData("templates", "pipeline.cs")]
    [InlineData("templates", "make.cs")]
    [InlineData("tests", "PipelineTests.cs")]
    [InlineData("tests", "SharedCopyTests.cs")]
    [InlineData("../../hooks", "stale-status.sh")]
    [InlineData("references", "brief.md")]
    public void TheSkillsCopyMatchesShared(string folder, string file)
    {
        var shared = FindUp("shared", file);
        var skill = FindUp("templates", "pipeline.cs") is { } t ? Path.GetDirectoryName(Path.GetDirectoryName(t)) : null;
        if (shared is null || skill is null)
            return;
        var copy = Path.GetFullPath(Path.Combine(skill, folder, file));
        Assert.True(File.Exists(copy), $"{copy} is missing: copy it from {shared}");
        Assert.True(File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(shared)),
            $"{copy} differs from {shared}: edit shared/ and copy it into both skills");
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
