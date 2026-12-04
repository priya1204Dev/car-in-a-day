using Microsoft.Extensions.Configuration;

namespace CarInADay.Infrastructure.Attachments;

public interface IAttachmentStore
{
    /// <summary>Saves the content under a new GUID name and returns that name.</summary>
    Task<string> SaveAsync(Stream content, CancellationToken ct);
    Stream OpenRead(string storedName);
    void Delete(string storedName);
}

/// <summary>
/// Private folder outside the web root (ATT-04). Files are named {guid} with no extension; the
/// user's file name is kept only in the database. No static-file middleware points here, so the
/// only way out is the authorised download endpoint (ATT-05).
/// </summary>
public sealed class LocalAttachmentStore : IAttachmentStore
{
    private readonly string _root;

    public LocalAttachmentStore(IConfiguration config)
    {
        _root = config["Attachments:Path"] is { Length: > 0 } path
            ? path
            : Path.Combine(DataSetup.DefaultDataFolder, "attachments");
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public async Task<string> SaveAsync(Stream content, CancellationToken ct)
    {
        var name = Guid.NewGuid().ToString("N");
        content.Position = 0;
        await using var file = new FileStream(PathOf(name), FileMode.CreateNew, FileAccess.Write);
        await content.CopyToAsync(file, ct);
        return name;
    }

    public Stream OpenRead(string storedName) =>
        new FileStream(PathOf(storedName), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);

    public void Delete(string storedName)
    {
        var path = PathOf(storedName);
        if (File.Exists(path)) File.Delete(path);
    }

    private string PathOf(string storedName) =>
        Guid.TryParseExact(storedName, "N", out _)
            ? Path.Combine(_root, storedName)
            : throw new ArgumentException("Stored names are GUIDs only.", nameof(storedName));
}
