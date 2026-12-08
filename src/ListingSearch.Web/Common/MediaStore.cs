using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Common;

/// <summary>
/// Files under <c>Media:Path</c> (default <c>App_Data/media</c>, outside the web root, never part of a publish) with random names, one <see cref="Media"/> row each.
/// Served by <c>GET /media/{name}</c>. Uploads (jpg, png, webp; magic-byte check; 4 MB cap) arrive with L11; B1 stores only seeded logos.
/// </summary>
public sealed partial class MediaStore(IConfiguration config, IHostEnvironment env, IDbContextFactory<SearchDbContext> factory)
{
    private static readonly Dictionary<string, string> Extensions = new() { ["image/webp"] = ".webp", ["image/png"] = ".png", ["image/jpeg"] = ".jpg" };

    /// <summary>Exactly what <see cref="StoreAsync"/> generates; anything else is not a media name.</summary>
    [GeneratedRegex(@"^[0-9a-f]{32}\.(webp|png|jpg)$")]
    private static partial Regex NamePattern();

    public string Folder
    {
        get
        {
            var configured = config["Media:Path"];
            var path = string.IsNullOrWhiteSpace(configured) ? "App_Data/media" : configured;
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(env.ContentRootPath, path));
        }
    }

    /// <summary>Writes the file and adds its row to <paramref name="db"/>; the caller saves. The row's <c>Id</c> is assigned by that save.</summary>
    public async Task<Media> StoreAsync(SearchDbContext db, byte[] bytes, string contentType, int width, int height, int? tenantId, CancellationToken ct = default)
    {
        if (!Extensions.TryGetValue(contentType, out var extension)) throw new ArgumentException("Unsupported content type.", nameof(contentType));
        var name = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant() + extension;
        Directory.CreateDirectory(Folder);
        await File.WriteAllBytesAsync(Path.Combine(Folder, name), bytes, ct);
        var media = new Media { FileName = name, ContentType = contentType, Bytes = bytes.Length, Width = width, Height = height, TenantId = tenantId, CreatedUtc = DateTime.UtcNow };
        db.MediaFiles.Add(media);
        return media;
    }

    /// <summary>The row and an open stream for a media name, or null when the name is not ours, has no row, or the file is missing. Never leaves <see cref="Folder"/>.</summary>
    public async Task<(Media Media, FileStream Stream)?> OpenAsync(string name, CancellationToken ct = default)
    {
        if (!NamePattern().IsMatch(name)) return null;
        await using var db = await factory.CreateDbContextAsync(ct);
        var media = await db.MediaFiles.AsNoTracking().FirstOrDefaultAsync(m => m.FileName == name, ct);
        if (media is null) return null;
        var folder = Folder;
        var full = Path.GetFullPath(Path.Combine(folder, name));
        if (!full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(full)) return null;
        return (media, new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true));
    }
}
