using RadioEncoder.Core.Folders;
using Xunit;

namespace RadioEncoder.Tests;

public sealed class FolderGuardTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("guard-").FullName;
    private readonly FolderGuard _guard;

    public FolderGuardTests()
    {
        Directory.CreateDirectory(Path.Combine(Root, "emissions"));
        Directory.CreateDirectory(Path.Combine(Root, ".ssh"));
        Directory.CreateDirectory(Outside);
        _guard = new([Root]);
    }

    private string Root => Path.Combine(_base, "radio");

    private string Outside => Path.Combine(_base, "secret");

    public void Dispose() => Directory.Delete(_base, recursive: true);

    [Theory]
    [InlineData("")]
    [InlineData("emissions")]
    [InlineData("emissions/nouveau/dossier")]
    public void Resolve_UnderRoot_IsAllowed(string relative)
    {
        var path = Path.Combine(Root, relative).TrimEnd('/');
        Assert.Equal(path, _guard.Resolve(path));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../secret")]
    [InlineData("emissions/../../secret")]
    [InlineData(".ssh")]
    [InlineData("emissions/.cache")]
    public void Resolve_OutsideOrHidden_IsRefused(string relative) =>
        Assert.Null(_guard.Resolve(Path.Combine(Root, relative)));

    [Fact]
    public void Resolve_RelativePath_IsRefused() => Assert.Null(_guard.Resolve("emissions"));

    [Theory]
    [InlineData("../secret")]
    [InlineData(".ssh")]
    public void Resolve_LinkLeavingAllowedArea_IsRefused(string target)
    {
        var link = Path.Combine(Root, "lien");
        Directory.CreateSymbolicLink(link, target);

        Assert.Null(_guard.Resolve(link));
        Assert.Null(_guard.Resolve(Path.Combine(link, "nouveau")));
    }

    [Fact]
    public void Resolve_InnerLink_ReturnsRealPath_AndLoopIsRefused()
    {
        Directory.CreateSymbolicLink(Path.Combine(Root, "raccourci"), Path.Combine(Root, "emissions"));
        File.CreateSymbolicLink(Path.Combine(Root, "boucle"), "boucle");

        Assert.Equal(Path.Combine(Root, "emissions"), _guard.Resolve(Path.Combine(Root, "raccourci")));
        Assert.Null(_guard.Resolve(Path.Combine(Root, "boucle")));
    }
}
