using System.Globalization;
using System.IO.Compression;
using System.Xml;

namespace HomeAutomation.Infrastructure.Ewelink;

/// <summary>
/// Reads the daily consumption of an eWeLink app energy export (.xlsx): rows <c>yyyy.MM.dd | kWh | cost</c> under month headings,
/// with a header row and a total row that are skipped. Only the first worksheet is read, with the .NET zip and XML readers (no
/// spreadsheet library). Inline, shared and numeric cells are accepted. A date that appears twice is an error.
/// </summary>
public static class EwelinkExportReader
{
    private const long MaximumEntryBytes = 16 * 1024 * 1024;

    public static IReadOnlyList<EwelinkMeasuredDay> Read(string path)
    {
        using var file = File.OpenRead(path);
        return Read(file);
    }

    public static IReadOnlyList<EwelinkMeasuredDay> Read(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var shared = zip.GetEntry("xl/sharedStrings.xml") is { } strings ? SharedStrings(strings) : [];
        var sheet = zip.GetEntry("xl/worksheets/sheet1.xml") ?? throw new InvalidDataException("The export has no first worksheet.");
        var days = new Dictionary<DateOnly, EwelinkMeasuredDay>();
        foreach (var row in Rows(sheet, shared))
        {
            if (row.Count < 2 || !DateOnly.TryParseExact(row[0].Trim(), "yyyy.MM.dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                continue;
            if (!decimal.TryParse(row[1].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var kwh) || kwh < 0 || kwh > 999_999)
                throw new InvalidDataException($"The export has an invalid value on {date:yyyy-MM-dd}.");
            if (!days.TryAdd(date, new(date, Math.Round(kwh, 2))))
                throw new InvalidDataException($"The export lists {date:yyyy-MM-dd} twice.");
        }
        return days.Values.OrderBy(day => day.Date).ToArray();
    }

    private static Stream Open(ZipArchiveEntry entry) =>
        entry.Length > MaximumEntryBytes ? throw new InvalidDataException("The export is too large.") : entry.Open();

    private static XmlReader Reader(Stream stream) =>
        XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true });

    private static List<string> SharedStrings(ZipArchiveEntry entry)
    {
        var strings = new List<string>();
        using var stream = Open(entry);
        using var xml = Reader(stream);
        while (xml.Read())
            if (xml is { NodeType: XmlNodeType.Element, LocalName: "si" }) strings.Add(Text(xml.ReadSubtree()));
        return strings;
    }

    /// <summary>The concatenated text of every <c>t</c> element in the subtree.</summary>
    private static string Text(XmlReader subtree)
    {
        using (subtree)
        {
            var text = new System.Text.StringBuilder();
            while (subtree.Read())
                if (subtree is { NodeType: XmlNodeType.Element, LocalName: "t" }) text.Append(subtree.ReadElementContentAsString());
            return text.ToString();
        }
    }

    private static IEnumerable<List<string>> Rows(ZipArchiveEntry entry, List<string> shared)
    {
        using var stream = Open(entry);
        using var xml = Reader(stream);
        while (xml.Read())
        {
            if (xml is not { NodeType: XmlNodeType.Element, LocalName: "row" } || xml.IsEmptyElement) continue;
            var cells = new SortedDictionary<int, string>();
            using var row = xml.ReadSubtree();
            while (row.Read())
            {
                if (row is not { NodeType: XmlNodeType.Element, LocalName: "c" }) continue;
                var column = Column(row.GetAttribute("r"), cells.Count == 0 ? 0 : cells.Keys.Max() + 1);
                var type = row.GetAttribute("t");
                string? value = null;
                if (!row.IsEmptyElement)
                    using (var cell = row.ReadSubtree())
                        while (cell.Read())
                        {
                            if (cell is { NodeType: XmlNodeType.Element, LocalName: "v" }) value = cell.ReadElementContentAsString();
                            else if (cell is { NodeType: XmlNodeType.Element, LocalName: "is" }) value = Text(cell.ReadSubtree());
                        }
                if (type == "s" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                    value = index < shared.Count ? shared[index] : null;
                cells[column] = value ?? "";
            }
            if (cells.Count == 0) continue;
            var values = new List<string>();
            for (var column = 0; column <= cells.Keys.Max(); column++) values.Add(cells.GetValueOrDefault(column, ""));
            yield return values;
        }
    }

    /// <summary>The zero-based column of a cell reference such as <c>B12</c>, or <paramref name="next"/> without one.</summary>
    private static int Column(string? reference, int next)
    {
        if (string.IsNullOrEmpty(reference)) return next;
        var column = 0;
        foreach (var character in reference)
        {
            if (!char.IsAsciiLetterUpper(character)) break;
            column = column * 26 + (character - 'A' + 1);
        }
        return column == 0 ? next : column - 1;
    }
}
