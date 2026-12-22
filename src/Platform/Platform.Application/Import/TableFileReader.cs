using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using Platform.Core.Results;

namespace Platform.Application.Import;

/// <summary>
/// MISS-16a: our own small reader of .xlsx and .csv files (the twin of the XlsxWorkbook writer - no paid component). What a file is comes from
/// its content, never its name. The file is somebody else's: its size, rows and expanded size are limited, and XML may not refer to anything
/// outside itself. The old .xls format and password-protected workbooks are refused in plain words.
/// </summary>
public static class TableFileReader
{
    public const int MaxBytes = 20 * 1024 * 1024;
    public const int MaxRows = 20_000;
    public const int MaxColumns = 100;

    /// <summary>The most text one part of a workbook may expand to (a small zip can hide a huge one).</summary>
    private const long MaxPartCharacters = 150_000_000;

    public static readonly Error Empty = Error.Validation("Platform.Import.Empty", "The file is empty.");
    public static readonly Error TooLarge = Error.Validation("Platform.Import.TooLarge", "The file is too large (at most 20 MB).");
    public static readonly Error TooManyRows = Error.Validation("Platform.Import.TooManyRows", "The file has too many rows (at most 20,000).");
    public static readonly Error OldOrProtected = Error.Validation("Platform.Import.OldOrProtected",
        "This is an old Excel file (.xls) or it has a password. Open it in Excel and save it as an .xlsx workbook without a password.");
    public static readonly Error NotReadable = Error.Validation("Platform.Import.NotReadable", "The file is not a readable Excel workbook or CSV file.");

    public static Result<TableFile> Read(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0) return Result.Failure<TableFile>(Empty);
        if (content.Length > MaxBytes) return Result.Failure<TableFile>(TooLarge);
        if (content.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0])) return Result.Failure<TableFile>(OldOrProtected);

        try
        {
            var rows = content.AsSpan().StartsWith("PK"u8) ? ReadWorkbook(content) : ReadCsv(content);
            if (rows is null) return Result.Failure<TableFile>(NotReadable);
            if (rows.Count > MaxRows) return Result.Failure<TableFile>(TooManyRows);
            return rows.Count == 0 ? Result.Failure<TableFile>(Empty) : Result.Success(new TableFile(rows));
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or IOException or NotSupportedException)
        {
            return Result.Failure<TableFile>(NotReadable);
        }
    }

    /// <summary>Keeps a row that has something in it; false once there are more rows than allowed (reading stops).</summary>
    private static bool Keep(List<TableRow> rows, int number, List<string> cells)
    {
        while (cells.Count > 0 && string.IsNullOrWhiteSpace(cells[^1])) cells.RemoveAt(cells.Count - 1);
        if (cells.Count > 0) rows.Add(new TableRow(number, cells));
        return rows.Count <= MaxRows;
    }

    // ---- .xlsx

    private static List<TableRow>? ReadWorkbook(byte[] content)
    {
        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        var sheet = FirstVisibleSheet(zip);
        if (sheet is null) return null;
        var shared = SharedStrings(zip);

        var rows = new List<TableRow>();
        using var xml = Open(sheet);
        var rowNumber = 0;
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "row") continue;
            rowNumber = int.TryParse(xml.GetAttribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var r) ? r : rowNumber + 1;
            var cells = new List<string>();
            if (!xml.IsEmptyElement)
            {
                var depth = xml.Depth;
                while (xml.Read() && !(xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth))
                    if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "c")
                        ReadCell(xml, cells, shared);
            }

            if (!Keep(rows, rowNumber, cells)) break;
        }

        return rows;
    }

    private static void ReadCell(XmlReader xml, List<string> cells, List<string> shared)
    {
        var column = ColumnIndex(xml.GetAttribute("r")) ?? cells.Count;
        var type = xml.GetAttribute("t") ?? "n";
        var raw = string.Empty;
        var inline = new StringBuilder();
        if (!xml.IsEmptyElement)
        {
            var depth = xml.Depth;
            xml.Read();
            while (!(xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth))
            {
                if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "v") { raw = xml.ReadElementContentAsString(); continue; }
                if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "is") { inline.Append(RichText(xml)); continue; }
                if (!xml.Read()) break;
            }
        }

        if (column >= MaxColumns) return;
        var text = type switch
        {
            "s" => int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < shared.Count ? shared[i] : string.Empty,
            "inlineStr" => inline.ToString(),
            "b" => raw == "1" ? "TRUE" : "FALSE",
            "n" => PlainNumber(raw),
            _ => raw,   // a formula's text, or an error such as #N/A
        };
        while (cells.Count <= column) cells.Add(string.Empty);
        cells[column] = text;
    }

    /// <summary>
    /// A stored number as a person sees it: 1.1000000000000001 is 1.1 and 6.29E+12 is written out. A whole number is kept digit by digit.
    /// </summary>
    private static string PlainNumber(string raw)
    {
        raw = raw.Trim();
        if (raw.Length == 0 || raw.All(char.IsAsciiDigit)) return raw;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || Math.Abs(value) > 1e27) return raw;
        return ((decimal)value).ToString("0.############################", CultureInfo.InvariantCulture);
    }

    /// <summary>The text of an "is" or "si" element: its runs joined, without the reading aids (rPh) of East Asian text. Ends after the element.</summary>
    private static string RichText(XmlReader xml)
    {
        if (xml.IsEmptyElement) { xml.Read(); return string.Empty; }
        var text = new StringBuilder();
        var depth = xml.Depth;
        xml.Read();
        while (!(xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth))
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "rPh") { xml.Skip(); continue; }
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "t") { text.Append(xml.ReadElementContentAsString()); continue; }
            if (!xml.Read()) break;
        }

        xml.Read();
        return text.ToString();
    }

    private static List<string> SharedStrings(ZipArchive zip)
    {
        var strings = new List<string>();
        if (Part(zip, "xl/sharedStrings.xml") is not { } entry) return strings;
        using var xml = Open(entry);
        xml.Read();
        while (!xml.EOF)
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "si") strings.Add(RichText(xml));
            else xml.Read();
        }

        return strings;
    }

    private static ZipArchiveEntry? FirstVisibleSheet(ZipArchive zip)
    {
        if (Part(zip, "xl/workbook.xml") is not { } workbook || Part(zip, "xl/_rels/workbook.xml.rels") is not { } relations) return null;
        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var xml = Open(relations))
            while (xml.Read())
                if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "Relationship" && xml.GetAttribute("Id") is { } id && xml.GetAttribute("Target") is { } target)
                    targets[id] = target;

        using (var xml = Open(workbook))
            while (xml.Read())
            {
                if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "sheet" || xml.GetAttribute("state") is "hidden" or "veryHidden") continue;
                string? id = null;
                while (xml.MoveToNextAttribute())
                    if (xml.LocalName == "id" && xml.NamespaceURI.Length > 0) id = xml.Value;
                if (id is null || !targets.TryGetValue(id, out var target)) continue;
                return Part(zip, target.StartsWith('/') ? target[1..] : "xl/" + target);
            }

        return null;
    }

    private static ZipArchiveEntry? Part(ZipArchive zip, string path)
        => zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase));

    private static XmlReader Open(ZipArchiveEntry entry) => XmlReader.Create(entry.Open(), new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxPartCharacters,
        CloseInput = true,
    });

    /// <summary>"C7" is column 2.</summary>
    private static int? ColumnIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return null;
        var index = 0;
        foreach (var c in reference.TakeWhile(char.IsAsciiLetterUpper).Take(4)) index = index * 26 + (c - 'A' + 1);
        return index == 0 ? null : index - 1;
    }

    // ---- .csv

    private static List<TableRow>? ReadCsv(byte[] content)
    {
        var text = Decode(content);
        if (text.Contains('\0')) return null;   // not a text file

        var start = 0;
        char separator;
        if (text.StartsWith("sep=", StringComparison.OrdinalIgnoreCase) && text.Length > 4 && text[4] is not ('\r' or '\n'))   // Excel's own hint
        {
            separator = text[4];
            var end = text.IndexOf('\n');
            start = end < 0 ? text.Length : end + 1;
        }
        else
        {
            separator = GuessSeparator(text);
        }

        var rows = new List<TableRow>();
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var number = start > 0 ? 2 : 1;
        void EndCell() { if (cells.Count < MaxColumns) cells.Add(cell.ToString()); cell.Clear(); }
        bool EndRow()
        {
            EndCell();
            var more = Keep(rows, number++, cells);
            cells = [];
            return more;
        }

        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && string.IsNullOrWhiteSpace(cell.ToString())) { cell.Clear(); quoted = true; }
            else if (c == separator) EndCell();
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (!EndRow()) return rows;
            }
            else cell.Append(c);
        }

        if (cell.Length > 0 || cells.Count > 0) EndRow();
        return rows;
    }

    /// <summary>UTF-8 or UTF-16 by the file's mark, else UTF-8 when it is valid, else the Arabic Windows code page Excel saves with.</summary>
    private static string Decode(byte[] content)
    {
        ReadOnlySpan<byte> bytes = content;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return Encoding.UTF8.GetString(bytes[3..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(1256)!.GetString(bytes);
        }
    }

    /// <summary>The separator found most often outside quotes in the first lines, preferring one every line has the same number of times.</summary>
    private static char GuessSeparator(string text)
    {
        char[] candidates = [',', ';', '\t', '|'];
        var lines = new List<int[]>();
        var counts = new int[candidates.Length];
        var (quoted, any) = (false, false);
        foreach (var c in text)
        {
            if (c == '"') quoted = !quoted;
            else if (c == '\n' && !quoted)
            {
                if (any) lines.Add(counts);
                (counts, any) = (new int[candidates.Length], false);
                if (lines.Count == 20) break;
                continue;
            }
            else if (!quoted && Array.IndexOf(candidates, c) is >= 0 and var i) counts[i]++;

            any |= !char.IsWhiteSpace(c);
        }

        if (any && lines.Count < 20) lines.Add(counts);
        if (lines.Count == 0) return ',';
        return candidates
            .Select((c, i) => (Separator: c, Least: lines.Min(l => l[i]), Total: lines.Sum(l => l[i])))
            .OrderByDescending(x => x.Least).ThenByDescending(x => x.Total)
            .First().Separator;
    }
}
