namespace ListingSearch.Web.Common;

// Origin: BeautifulDayRealty src/BeautifulDay.Web/Common/SitePaths.cs at commit 342e38c, copied once (architecture 1.2); namespace only changed. Owned here.

/// <summary>Folders named in configuration: absolute, or relative to the content root (D1.3).</summary>
public static class SitePaths
{
    public const string KeyPathKey = "DataProtection:KeyPath";
    public const string MediaPathKey = "Media:Path";

    public static string? Resolve(IConfiguration config, string key, string contentRoot)
    {
        var value = (config[key] ?? "").Trim();
        if (value.Length == 0) return null;
        return Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(contentRoot, value));
    }

    /// <summary>Creates the folder when missing, then creates and deletes a temporary file.</summary>
    public static bool IsWritable(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, ".write-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
