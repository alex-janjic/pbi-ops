using System.Xml;
using System.Xml.Linq;

namespace PbiOps.Core.Hosting;

/// <summary>One parameter of a paginated report, as its definition declares it.</summary>
/// <param name="DataType">"String", "Integer", "Float", "Boolean" or "DateTime".</param>
/// <param name="Prompt">What the report asks the person. Null when the parameter is not asked for.</param>
/// <param name="DefaultValues">The values used when none is given. Empty when the default comes from a query or there is none.</param>
/// <param name="AllowedValues">The fixed choices, when the definition lists them. Empty when any value goes or the choices come from a query.</param>
public sealed record ReportParameter(
    string Name, string DataType, string? Prompt, bool Nullable, bool AllowBlank, bool MultiValue, bool Hidden,
    IReadOnlyList<string> DefaultValues, IReadOnlyList<ParameterChoice> AllowedValues);

public sealed record ParameterChoice(string Value, string? Label);

/// <summary>
/// Reads the parameters out of a paginated report definition (.rdl). The
/// definition is the uploaded release, so this asks Power BI nothing.
/// </summary>
public static class ReportParameters
{
    public static IReadOnlyList<ReportParameter> Read(byte[] definition)
    {
        XDocument document;
        try
        {
            using var stream = new MemoryStream(definition);
            // An uploaded file is untrusted: no DTD, no external entities, nothing fetched.
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return [];
        }

        // Report definitions come in several schema versions that differ only in namespace, so names are matched without it.
        static IEnumerable<XElement> Children(XElement? parent, string name) => parent?.Elements().Where(x => x.Name.LocalName == name) ?? [];
        static XElement? Child(XElement? parent, string name) => Children(parent, name).FirstOrDefault();
        static bool Flag(XElement parameter, string name) => string.Equals(Child(parameter, name)?.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase);

        return [.. Children(Child(document.Root, "ReportParameters"), "ReportParameter").Select(parameter => new ReportParameter(
            (string?)parameter.Attribute("Name") ?? "",
            Child(parameter, "DataType")?.Value.Trim() is { Length: > 0 } type ? type : "String",
            Child(parameter, "Prompt")?.Value is { Length: > 0 } prompt ? prompt : null,
            Flag(parameter, "Nullable"),
            Flag(parameter, "AllowBlank"),
            Flag(parameter, "MultiValue"),
            Flag(parameter, "Hidden"),
            [.. Children(Child(Child(parameter, "DefaultValue"), "Values"), "Value").Select(x => x.Value)],
            [.. Children(Child(Child(parameter, "ValidValues"), "ParameterValues"), "ParameterValue")
                .Select(x => new ParameterChoice(Child(x, "Value")?.Value ?? "", Child(x, "Label")?.Value))]))
            .Where(x => x.Name.Length > 0)];
    }
}
