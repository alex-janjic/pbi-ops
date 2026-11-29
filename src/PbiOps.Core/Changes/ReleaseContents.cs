using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using PbiOps.Core.Catalog;
using PbiOps.Core.Hosting;

namespace PbiOps.Core.Changes;

/// <summary>A data source a paginated report declares. Where it points is not kept: a connection string can hold a secret.</summary>
/// <param name="Provider">The kind of source, as the definition names it, for example "SQL" or "ODBC". Null for a shared data source.</param>
/// <param name="Fingerprint">Changes when where it points changes. Never shown.</param>
public sealed record ReleaseDataSource(string Name, string? Provider, string Fingerprint);

/// <param name="DataSource">The data source its query runs against. Null for a shared dataset.</param>
/// <param name="QueryFingerprint">Changes when the query changes. The query itself is not kept.</param>
public sealed record ReleaseDataset(string Name, string? DataSource, string QueryFingerprint, IReadOnlyList<string> Fields);

/// <summary>What a parameter asks of whoever runs the report.</summary>
/// <param name="NeedsValue">True when the report cannot run unless a value is given: no default, and it may not be left empty.</param>
public sealed record ReleaseParameter(ReportParameter Parameter, bool NeedsValue);

/// <summary>
/// What can be read out of a release's file without asking Power BI anything:
/// for a paginated report its parameters, data sources, datasets and
/// subreports; for a Power BI report its pages and whether it carries a model.
/// </summary>
/// <param name="Readable">False when the file could not be read. Everything else is then empty.</param>
/// <param name="Unreadable">Why it could not be read, in a sentence.</param>
/// <param name="CarriesModel">For a Power BI report: whether the file holds its semantic model. Null when that cannot be told, and for a paginated report.</param>
public sealed record ReleaseFacts(
    bool Readable,
    string? Unreadable,
    IReadOnlyList<ReleaseParameter> Parameters,
    IReadOnlyList<ReleaseDataSource> DataSources,
    IReadOnlyList<ReleaseDataset> Datasets,
    IReadOnlyList<string> Subreports,
    IReadOnlyList<string> Pages,
    bool? CarriesModel)
{
    public static ReleaseFacts NotRead(string why) => new(false, why, [], [], [], [], [], null);
}

/// <summary>Reads what a release's file says about itself. The file is untrusted: nothing is fetched, expanded without limit or written to disk.</summary>
public static class ReleaseInspector
{
    /// <summary>The most that is read out of one part of a Power BI report file.</summary>
    public const int MaximumPartBytes = 64 * 1024 * 1024;

    public const int MaximumPages = 500;

    public static ReleaseFacts Read(CatalogKind kind, byte[] content) => kind switch
    {
        CatalogKind.PaginatedReport => Paginated(content),
        CatalogKind.PowerBiReport => PowerBi(content),
        _ => ReleaseFacts.NotRead("A semantic model has no file of its own."),
    };

    private static string Fingerprint(string? text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes((text ?? "").Trim())))[..16];

    private static ReleaseFacts Paginated(byte[] content)
    {
        XDocument document;
        try
        {
            using var stream = new MemoryStream(content);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return ReleaseFacts.NotRead("The file is not a report definition that can be read.");
        }

        // Report definitions come in several schema versions that differ only in namespace, so names are matched without it.
        static IEnumerable<XElement> Children(XElement? parent, string name) => parent?.Elements().Where(x => x.Name.LocalName == name) ?? [];
        static XElement? Child(XElement? parent, string name) => Children(parent, name).FirstOrDefault();
        static string? Text(XElement? element) => element?.Value.Trim() is { Length: > 0 } text ? text : null;

        var root = document.Root;
        var withDefault = Children(Child(root, "ReportParameters"), "ReportParameter")
            .Where(x => Child(x, "DefaultValue") is not null).Select(x => (string?)x.Attribute("Name") ?? "").ToHashSet();

        return new ReleaseFacts(
            true, null,
            // A default may come from a query, which lists no values but is a default all the same.
            [.. ReportParameters.Read(content).Select(x => new ReleaseParameter(x, !withDefault.Contains(x.Name) && !x.Nullable))],
            [.. Children(Child(root, "DataSources"), "DataSource")
                .Select(x => (Name: (string?)x.Attribute("Name") ?? "", Properties: Child(x, "ConnectionProperties"), Reference: Text(Child(x, "DataSourceReference"))))
                .Where(x => x.Name.Length > 0)
                .Select(x => new ReleaseDataSource(
                    x.Name, Text(Child(x.Properties, "DataProvider")), Fingerprint(x.Reference ?? Text(Child(x.Properties, "ConnectString")))))],
            [.. Children(Child(root, "DataSets"), "DataSet")
                .Select(x => (Name: (string?)x.Attribute("Name") ?? "", Query: Child(x, "Query"), Shared: Child(x, "SharedDataSet"), Fields: Child(x, "Fields")))
                .Where(x => x.Name.Length > 0)
                .Select(x => new ReleaseDataset(
                    x.Name, Text(Child(x.Query, "DataSourceName")),
                    Fingerprint(Text(Child(x.Query, "CommandText")) ?? Text(Child(x.Shared, "SharedDataSetReference"))),
                    [.. Children(x.Fields, "Field").Select(f => (string?)f.Attribute("Name") ?? "").Where(f => f.Length > 0)]))],
            [.. (root?.Descendants() ?? []).Where(x => x.Name.LocalName == "Subreport").Select(x => Text(Child(x, "ReportName")))
                .Where(x => x is not null).Select(x => Path.GetFileName(x!)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)],
            [],
            null);
    }

    private static ReleaseFacts PowerBi(byte[] content)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
            var carriesModel = archive.Entries.Any(x => x.FullName is "DataModel" or "DataModelSchema");

            // The older layout: one JSON document, UTF-16, with every page as a "section".
            if (archive.GetEntry("Report/Layout") is { } layout)
            {
                if (Part(layout) is not { } bytes) return ReleaseFacts.NotRead("The report's layout is too large to read.");
                using var json = JsonDocument.Parse(Encoding.Unicode.GetString(bytes).TrimStart('﻿'));
                var pages = json.RootElement.TryGetProperty("sections", out var sections) && sections.ValueKind == JsonValueKind.Array
                    ? sections.EnumerateArray().Select(Named).Where(x => x is not null).Take(MaximumPages).ToList()
                    : [];
                return new ReleaseFacts(true, null, [], [], [], [], [.. pages!], carriesModel);
            }

            // The newer layout: a folder per page, each with a small JSON document of its own.
            var files = archive.Entries.Where(x => x.FullName.StartsWith("Report/definition/pages/", StringComparison.OrdinalIgnoreCase)
                && x.FullName.EndsWith("/page.json", StringComparison.OrdinalIgnoreCase)).Take(MaximumPages).ToList();
            if (files.Count > 0)
            {
                var pages = new List<string>();
                foreach (var file in files)
                {
                    if (Part(file) is not { } bytes) continue;
                    using var json = JsonDocument.Parse(bytes);
                    if (Named(json.RootElement) is { } name) pages.Add(name);
                }

                return new ReleaseFacts(true, null, [], [], [], [], pages, carriesModel);
            }

            return ReleaseFacts.NotRead("The file holds no report layout that can be read.");
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or DecoderFallbackException)
        {
            return ReleaseFacts.NotRead("The file is not a Power BI report that can be read.");
        }

        static string? Named(JsonElement element) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty("displayName", out var name) && name.ValueKind == JsonValueKind.String
                ? name.GetString()
                : null;
    }

    /// <summary>One part of the archive, read up to the limit. Null when it is larger: a small archive can claim to hold anything.</summary>
    private static byte[]? Part(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + read > MaximumPartBytes) return null;
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}

public enum ReleaseChangeKind
{
    Added,
    Removed,
    Changed,
}

/// <summary>One difference between two releases of the same report.</summary>
/// <param name="Area">What kind of thing changed: "parameter", "data source", "dataset", "subreport", "page" or "model".</param>
/// <param name="Text">The change in a sentence.</param>
/// <param name="NeedsFollowing">True when something outside the report has to change with it: whoever sends parameters, or what it is pointed at.</param>
public sealed record ReleaseChange(string Area, ReleaseChangeKind Kind, string Name, string Text, bool NeedsFollowing);

/// <summary>
/// Says what changed between two releases, as far as their files show it. It
/// compares what the files declare, not how the report looks: a moved column
/// or a new colour is not a difference here.
/// </summary>
public static class ReleaseDiff
{
    public static IReadOnlyList<ReleaseChange> Between(ReleaseFacts older, ReleaseFacts newer)
    {
        if (!older.Readable || !newer.Readable) return [];

        var changes = new List<ReleaseChange>();
        void Add(string area, ReleaseChangeKind kind, string name, string text, bool follow = false) => changes.Add(new(area, kind, name, text, follow));
        static string Listed(IEnumerable<string> names) => string.Join(", ", names);

        /* Parameters: what whoever runs the report has to send. */
        var before = older.Parameters.ToDictionary(x => x.Parameter.Name, StringComparer.OrdinalIgnoreCase);
        var after = newer.Parameters.ToDictionary(x => x.Parameter.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, now) in after.Where(x => !before.ContainsKey(x.Key)))
        {
            Add("parameter", ReleaseChangeKind.Added, name, now.NeedsValue
                ? $"Parameter {name} is new and needs a value: it has no default and may not be left empty. Whoever runs the report has to send it."
                : $"Parameter {name} is new. It has a default or may be left empty, so nobody has to send it.", now.NeedsValue);
        }

        foreach (var (name, _) in before.Where(x => !after.ContainsKey(x.Key)))
        {
            Add("parameter", ReleaseChangeKind.Removed, name, $"Parameter {name} is gone. A schedule or a caller that still sends it sends something the report no longer takes.", true);
        }

        foreach (var (name, now) in after.Where(x => before.ContainsKey(x.Key)))
        {
            var (was, said) = (before[name], new List<string>());
            var follow = false;
            if (!string.Equals(was.Parameter.DataType, now.Parameter.DataType, StringComparison.OrdinalIgnoreCase))
            {
                said.Add($"its type changed from {was.Parameter.DataType} to {now.Parameter.DataType}");
                follow = true;
            }

            if (was.Parameter.MultiValue != now.Parameter.MultiValue)
            {
                said.Add(now.Parameter.MultiValue ? "it now takes several values" : "it now takes one value only");
                follow |= !now.Parameter.MultiValue;
            }

            if (!was.NeedsValue && now.NeedsValue)
            {
                said.Add("it now needs a value");
                follow = true;
            }
            else if (was.NeedsValue && !now.NeedsValue)
            {
                said.Add("it no longer needs a value");
            }

            var choicesBefore = was.Parameter.AllowedValues.Select(x => x.Value).ToHashSet();
            var choicesAfter = now.Parameter.AllowedValues.Select(x => x.Value).ToHashSet();
            if (!choicesBefore.SetEquals(choicesAfter))
            {
                var gone = choicesBefore.Except(choicesAfter).Order(StringComparer.Ordinal).ToList();
                said.Add(gone.Count > 0 ? $"it no longer accepts {Listed(gone.Take(5))}{(gone.Count > 5 ? $" and {gone.Count - 5} more" : "")}" : "it accepts more values than before");
                follow |= gone.Count > 0;
            }

            if (!was.Parameter.DefaultValues.SequenceEqual(now.Parameter.DefaultValues) && was.NeedsValue == now.NeedsValue) said.Add("its default changed");
            if (was.Parameter.Hidden != now.Parameter.Hidden) said.Add(now.Parameter.Hidden ? "it is now hidden" : "it is no longer hidden");

            if (said.Count > 0) Add("parameter", ReleaseChangeKind.Changed, name, $"Parameter {name}: {Listed(said)}.", follow);
        }

        /* Data sources: what the report is pointed at. */
        var sourcesBefore = older.DataSources.ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        var sourcesAfter = newer.DataSources.ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, now) in sourcesAfter.Where(x => !sourcesBefore.ContainsKey(x.Key)))
        {
            Add("data source", ReleaseChangeKind.Added, name,
                $"Data source {name} is new{(now.Provider is null ? "" : $" ({now.Provider})")}. It has to be pointed at a connection like the others.", true);
        }

        foreach (var (name, _) in sourcesBefore.Where(x => !sourcesAfter.ContainsKey(x.Key)))
        {
            Add("data source", ReleaseChangeKind.Removed, name, $"Data source {name} is gone.");
        }

        foreach (var (name, now) in sourcesAfter.Where(x => sourcesBefore.ContainsKey(x.Key)))
        {
            var was = sourcesBefore[name];
            if (!string.Equals(was.Provider, now.Provider, StringComparison.OrdinalIgnoreCase))
            {
                Add("data source", ReleaseChangeKind.Changed, name,
                    $"Data source {name} changed kind, from {was.Provider ?? "a shared source"} to {now.Provider ?? "a shared source"}. The connection it is pointed at has to be of that kind.", true);
            }
            else if (was.Fingerprint != now.Fingerprint)
            {
                Add("data source", ReleaseChangeKind.Changed, name, $"Data source {name} points somewhere else in the file. A plan points it at the customer's connection either way.");
            }
        }

        /* Datasets: what the report reads. */
        var setsBefore = older.Datasets.ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        var setsAfter = newer.Datasets.ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var name in setsAfter.Keys.Where(x => !setsBefore.ContainsKey(x))) Add("dataset", ReleaseChangeKind.Added, name, $"Dataset {name} is new.");
        foreach (var name in setsBefore.Keys.Where(x => !setsAfter.ContainsKey(x))) Add("dataset", ReleaseChangeKind.Removed, name, $"Dataset {name} is gone.");
        foreach (var (name, now) in setsAfter.Where(x => setsBefore.ContainsKey(x.Key)))
        {
            var (was, said) = (setsBefore[name], new List<string>());
            if (was.QueryFingerprint != now.QueryFingerprint) said.Add("its query changed");
            if (!string.Equals(was.DataSource, now.DataSource, StringComparison.OrdinalIgnoreCase)) said.Add($"it now reads from {now.DataSource ?? "a shared dataset"}");
            var added = now.Fields.Except(was.Fields, StringComparer.OrdinalIgnoreCase).ToList();
            var gone = was.Fields.Except(now.Fields, StringComparer.OrdinalIgnoreCase).ToList();
            if (added.Count > 0) said.Add($"{(added.Count == 1 ? "field" : "fields")} added: {Listed(added.Take(5))}{(added.Count > 5 ? $" and {added.Count - 5} more" : "")}");
            if (gone.Count > 0) said.Add($"{(gone.Count == 1 ? "field" : "fields")} removed: {Listed(gone.Take(5))}{(gone.Count > 5 ? $" and {gone.Count - 5} more" : "")}");
            if (said.Count > 0) Add("dataset", ReleaseChangeKind.Changed, name, $"Dataset {name}: {Listed(said)}.");
        }

        /* Subreports: other reports that must be in the same workspace. */
        foreach (var name in newer.Subreports.Except(older.Subreports, StringComparer.OrdinalIgnoreCase))
        {
            Add("subreport", ReleaseChangeKind.Added, name, $"It now uses the subreport {name}, which has to be in the same workspace.", true);
        }

        foreach (var name in older.Subreports.Except(newer.Subreports, StringComparer.OrdinalIgnoreCase))
        {
            Add("subreport", ReleaseChangeKind.Removed, name, $"It no longer uses the subreport {name}.");
        }

        /* Pages and the model, for a Power BI report. */
        foreach (var name in newer.Pages.Except(older.Pages, StringComparer.Ordinal)) Add("page", ReleaseChangeKind.Added, name, $"Page {name} is new.");
        foreach (var name in older.Pages.Except(newer.Pages, StringComparer.Ordinal)) Add("page", ReleaseChangeKind.Removed, name, $"Page {name} is gone, or was renamed.");
        if (older.CarriesModel is { } had && newer.CarriesModel is { } has && had != has)
        {
            Add("model", ReleaseChangeKind.Changed, "Semantic model", has
                ? "The file now carries its semantic model. Publishing it replaces the model too."
                : "The file no longer carries a semantic model. Publishing it does not bring one.", true);
        }

        return changes;
    }
}
