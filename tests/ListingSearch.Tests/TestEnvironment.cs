using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace ListingSearch.Tests;

/// <summary>A host environment whose content root is the web project, for tests that build the seeder or media store by hand.</summary>
public sealed class TestEnvironment : IHostEnvironment
{
    public string EnvironmentName { get; set; } = Environments.Development;
    public string ApplicationName { get; set; } = "ListingSearch.Web";
    public string ContentRootPath { get; set; } = Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web");
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
