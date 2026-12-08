using ListingSearch.Contract;

namespace ListingSearch.Contract.Tests;

public class ContractVersionTests
{
    [Fact]
    public void Value_is_one()
    {
        Assert.Equal("1", ContractVersion.Value);
    }

    [Fact]
    public void Contract_document_declares_the_same_version()
    {
        var doc = File.ReadAllText(Path.Combine(FindRoot(), "docs", "SEARCH_URL_CONTRACT.md"));
        Assert.Contains($"**Contract version: {ContractVersion.Value}**", doc);
    }

    [Fact]
    public void Contract_assembly_references_no_framework_or_web_assemblies()
    {
        var forbidden = new[] { "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "ListingSearch.Web" };
        var refs = typeof(ContractVersion).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? "")
            .Where(n => forbidden.Any(f => n.StartsWith(f, StringComparison.Ordinal)))
            .ToList();
        Assert.Empty(refs);
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RealEstateMLS.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
