using System.Xml;
using PbiOps.Core.Catalog;

namespace PbiOps.Core.Changes;

/// <summary>
/// One version of a standard report, as a file an operator uploaded: the
/// thing a rollout publishes. Uploading a release changes nothing in Power BI.
/// </summary>
public sealed class Release
{
    public const int MaximumNameLength = 400;
    public const int MaximumVersionLength = 50;
    public const int MaximumFileNameLength = 260;

    public Guid Id { get; private set; }

    public Guid ConnectionId { get; private set; }

    /// <summary>The catalog item it is a version of, by the item's name.</summary>
    public string Name { get; private set; } = "";

    public CatalogKind Kind { get; private set; }

    /// <summary>What the operator calls this version, for example "2026.11" or "3".</summary>
    public string Version { get; private set; } = "";

    public string FileName { get; private set; } = "";

    public long Size { get; private set; }

    /// <summary>The SHA-256 of the file, in hex, so the same file uploaded twice can be told.</summary>
    public string Sha256 { get; private set; } = "";

    public DateTimeOffset UploadedAt { get; private set; }

    public string UploadedBy { get; private set; } = "";

    /// <summary>The customer's own report this release was made from, when one was promoted to standard. For example "Contoso: Regional-Sales".</summary>
    public string? PromotedFrom { get; private set; }

    public const int MaximumPromotedFromLength = 600;

    private Release() { }

    public static Release Create(
        Guid connectionId, CatalogKey key, string version, string fileName, long size, string sha256, string uploadedBy, DateTimeOffset now,
        string? promotedFrom = null) => new()
        {
            Id = Guid.CreateVersion7(now),
            ConnectionId = connectionId,
            Name = key.Name,
            Kind = key.Kind,
            Version = version,
            FileName = fileName,
            Size = size,
            Sha256 = sha256,
            UploadedAt = now,
            UploadedBy = uploadedBy,
            PromotedFrom = promotedFrom is { Length: > MaximumPromotedFromLength } tooLong ? tooLong[..MaximumPromotedFromLength] : promotedFrom,
        };
}

/// <summary>The file of a release. Kept apart so that listing releases never reads the files.</summary>
public sealed class ReleaseContent
{
    public Guid ReleaseId { get; private set; }

    public byte[] Content { get; private set; } = [];

    private ReleaseContent() { }

    public static ReleaseContent Create(Guid releaseId, byte[] content) => new() { ReleaseId = releaseId, Content = content };
}

/// <summary>Looks at an uploaded file and says what it is, or why it cannot be a release.</summary>
public static class ReleaseFile
{
    /// <param name="Kind">What the file is, when it is something that can be published.</param>
    /// <param name="Problem">Why it cannot be a release, in a sentence.</param>
    public readonly record struct Inspection(CatalogKind? Kind, string? Problem);

    public static Inspection Inspect(string fileName, ReadOnlySpan<byte> content)
    {
        if (content.IsEmpty) return new(null, "The file is empty.");

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        switch (extension)
        {
            case ".rdl":
                return IsReportDefinition(content)
                    ? new(CatalogKind.PaginatedReport, null)
                    : new(null, "This is not a paginated report definition: a .rdl file is XML with a Report element at its root.");

            case ".pbix":
                // A .pbix file is a ZIP archive. Its contents are Power BI's business; the envelope is checked.
                return content.Length > 4 && content[0] == 'P' && content[1] == 'K' && content[2] == 3 && content[3] == 4
                    ? new(CatalogKind.PowerBiReport, null)
                    : new(null, "This is not a Power BI report file: a .pbix file is a ZIP archive, and this is not one.");

            default:
                return new(null, "Upload a .rdl file for a paginated report or a .pbix file for a Power BI report.");
        }
    }

    private static bool IsReportDefinition(ReadOnlySpan<byte> content)
    {
        try
        {
            using var stream = new MemoryStream(content.ToArray());
            // An uploaded file is untrusted: no DTD, no external entities, nothing fetched.
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            reader.MoveToContent();
            return reader.NodeType == XmlNodeType.Element && reader.LocalName == "Report";
        }
        catch (XmlException)
        {
            return false;
        }
    }
}

/// <summary>Where the files of releases are read from, by whatever carries a plan out.</summary>
public interface IReleaseStore
{
    /// <summary>The release and its file. Null when there is no such release.</summary>
    Task<(Release Release, byte[] Content)?> ReadAsync(Guid releaseId, CancellationToken cancellationToken);
}
