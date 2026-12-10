using System.Text.RegularExpressions;

namespace ListingSearch.Tests;

public class GuardTests
{
    private static IEnumerable<string> SourceFiles(string pattern) =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot.Path, "src"), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));

    [Fact]
    public void Razor_files_exist_to_guard()
    {
        Assert.NotEmpty(SourceFiles("*.razor"));
    }

    [Fact]
    public void Razor_files_have_no_blazor_script_style_or_inline_script()
    {
        // A script element needs a src, except the JSON-LD data block (type application/ld+json), which no script engine runs.
        var inlineScript = new Regex(@"<script(?![^>]*(\ssrc\s*=|application/ld\+json))", RegexOptions.IgnoreCase);
        foreach (var file in SourceFiles("*.razor"))
        {
            var text = File.ReadAllText(file);
            Assert.False(text.Contains("blazor.web.js", StringComparison.OrdinalIgnoreCase), $"{file}: blazor.web.js");
            Assert.False(text.Contains("<style", StringComparison.OrdinalIgnoreCase), $"{file}: <style");
            Assert.False(text.Contains("style=\"", StringComparison.OrdinalIgnoreCase), $"{file}: style attribute");
            Assert.False(inlineScript.IsMatch(text), $"{file}: script element without src");
        }
    }

    [Fact]
    public void Tracked_appsettings_contain_no_secrets()
    {
        var files = SourceFiles("appsettings*.json").Where(f => !f.EndsWith("appsettings.Local.json", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var bad in new[] { "Password=", "User Id=", "databaseasp.net", "REPLACE" })
                Assert.False(text.Contains(bad, StringComparison.OrdinalIgnoreCase), $"{file}: {bad}");
        }
        var main = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web", "appsettings.json"));
        Assert.Contains("(localdb)", main);
    }

    [Fact]
    public void No_tracked_settings_file_holds_a_feed_access_token()
    {
        var token = new Regex("\"AccessToken\"\\s*:\\s*\"[^\"]+\"", RegexOptions.IgnoreCase);
        foreach (var file in SourceFiles("appsettings*.json"))
            Assert.False(token.IsMatch(File.ReadAllText(file)), $"{file}: non-empty AccessToken");
    }

    [Fact]
    public void Production_settings_hold_no_placeholder_password_or_development_switch()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web", "appsettings.Production.json"));
        foreach (var bad in new[] { "REPLACE", "Password", "AllowAccountQuery", "SITE_ID_NOT_SET" })
            Assert.DoesNotContain(bad, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"search-admin.beautifuldayrealty.com\"", text);
    }

    [Fact]
    public void The_publish_profile_never_saves_the_password()
    {
        var profile = Directory.EnumerateFiles(Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web", "Properties", "PublishProfiles"), "*.pubxml").Single();
        var text = File.ReadAllText(profile);
        Assert.Contains("<_SavePWD>false</_SavePWD>", text);
        Assert.DoesNotContain("<Password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SITE_ID_NOT_SET", text);
    }

    [Fact]
    public void Migrate_is_called_only_inside_the_Development_branch_of_Program()
    {
        var call = new Regex(@"\.Migrate(Async)?\(");
        var offenders = new List<string>();
        foreach (var file in SourceFiles("*.cs").Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}")))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in call.Matches(text))
            {
                var branch = text[..m.Index].LastIndexOf("if (", StringComparison.Ordinal);
                var inDevelopment = Path.GetFileName(file) == "Program.cs" && branch >= 0 && text[branch..m.Index].Contains("IsDevelopment()");
                if (!inDevelopment) offenders.Add(file);
            }
        }
        Assert.Empty(offenders);
        Assert.Contains(SourceFiles("Program.cs"), f => call.IsMatch(File.ReadAllText(f)));
    }

    [Fact]
    public void The_wake_workflow_uses_no_secret_and_names_only_the_site_host()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot.Path, ".github", "workflows", "wake.yml"));
        Assert.DoesNotContain("secrets.", text, StringComparison.OrdinalIgnoreCase);
        var hosts = Regex.Matches(text, @"https?://([^/\s]+)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Equal(["search.beautifuldayrealty.com"], hosts);
        Assert.Contains("permissions: {}", text);
    }

    [Fact]
    public void Gitignore_lists_required_entries()
    {
        var lines = File.ReadAllLines(Path.Combine(RepoRoot.Path, ".gitignore")).Select(l => l.Trim()).ToList();
        foreach (var entry in new[] { "appsettings.Local.json", "App_Data/", ".local/", "*.pubxml.user" })
            Assert.Contains(entry, lines);
    }

    [Fact]
    public void No_tracked_settings_file_holds_a_settings_token_and_the_area_text_is_in_the_diag_endpoint()
    {
        var token = new Regex("\"SettingsToken\"\\s*:\\s*\"[^\"]+\"", RegexOptions.IgnoreCase);
        foreach (var file in SourceFiles("appsettings*.json"))
            Assert.False(token.IsMatch(File.ReadAllText(file)), $"{file}: non-empty SettingsToken");
        var diag = File.ReadAllText(Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web", "Common", "Diagnostics.cs"));
        Assert.Contains("(change pending)", diag);
        Assert.Contains("everywhere", diag);
    }

    [Fact]
    public void No_tracked_settings_file_holds_a_lead_intake_token()
    {
        var token = new Regex("\"Token\"\\s*:\\s*\"[^\"]+\"", RegexOptions.IgnoreCase);
        foreach (var file in SourceFiles("appsettings*.json"))
            Assert.False(token.IsMatch(File.ReadAllText(file)), $"{file}: non-empty Leads token");
    }

    [Fact]
    public void No_source_file_ignores_the_tenant_query_filters()
    {
        foreach (var file in SourceFiles("*.cs").Concat(SourceFiles("*.razor")))
            Assert.DoesNotContain("IgnoreQueryFilters(", File.ReadAllText(file));
    }
}
