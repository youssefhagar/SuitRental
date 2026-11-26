using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace SuitRental.Application;

/// <summary>Writes a report as a right-to-left Excel workbook, one sheet per table. No external library.</summary>
public static class XlsxExporter
{
    public static void Save(ReportDocument report, string path)
    {
        // Build next to the target so a failure never leaves a half-written file behind.
        var temp = path + ".tmp";
        try
        {
            using (var stream = File.Create(temp)) Write(report, stream);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public static void Write(ReportDocument report, Stream stream)
    {
        var sheets = new List<(string Name, string Xml)> { ("الملخص", Summary(report)) };
        foreach (var table in report.Tables) sheets.Add((table.Title, TableSheet(report, table)));
        var names = UniqueNames(sheets.Select(x => x.Name));

        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        var types = new StringBuilder("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
        var book = new StringBuilder("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
        var rels = new StringBuilder("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (int i = 0; i < sheets.Count; i++)
        {
            int n = i + 1;
            types.Append($"<Override PartName=\"/xl/worksheets/sheet{n}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            book.Append($"<sheet name=\"{Escape(names[i])}\" sheetId=\"{n}\" r:id=\"rId{n}\"/>");
            rels.Append($"<Relationship Id=\"rId{n}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{n}.xml\"/>");
            Add(zip, $"xl/worksheets/sheet{n}.xml", sheets[i].Xml);
        }
        rels.Append($"<Relationship Id=\"rId{sheets.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
        Add(zip, "[Content_Types].xml", types.Append("</Types>").ToString());
        Add(zip, "_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Add(zip, "xl/workbook.xml", book.Append("</sheets></workbook>").ToString());
        Add(zip, "xl/_rels/workbook.xml.rels", rels.ToString());
        // Styles: 0 normal, 1 header, 2 money/number, 3 title
        Add(zip, "xl/styles.xml", "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><fonts count=\"4\"><font><sz val=\"11\"/><name val=\"Arial\"/></font><font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Arial\"/></font><font><sz val=\"11\"/><name val=\"Arial\"/></font><font><b/><sz val=\"15\"/><color rgb=\"FF203B53\"/><name val=\"Arial\"/></font></fonts><fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF203B53\"/></patternFill></fill></fills><borders count=\"1\"><border/></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"4\"><xf/><xf fontId=\"1\" fillId=\"2\" applyFont=\"1\" applyFill=\"1\"/><xf numFmtId=\"4\" applyNumberFormat=\"1\"/><xf fontId=\"3\" applyFont=\"1\"/></cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>");
    }

    private static string Summary(ReportDocument r)
    {
        var rows = new List<(Cell[] Cells, int Style)>
        {
            (new Cell[] { r.Title }, 3), (new Cell[] { r.Period }, 0), (Array.Empty<Cell>(), 0),
            (new Cell[] { "المؤشر", "القيمة", "توضيح" }, 1)
        };
        rows.AddRange(r.Metrics.Select(m => (new Cell[] { m.Label, m.Value, m.Hint }, 0)));
        return Sheet(rows, 3);
    }

    private static string TableSheet(ReportDocument r, ReportTable t)
    {
        var rows = new List<(Cell[], int)>
        {
            (new Cell[] { t.Title }, 3), (new Cell[] { r.Period }, 0), (Array.Empty<Cell>(), 0),
            (t.Headers.Select(h => new Cell(h)).ToArray(), 1)
        };
        rows.AddRange(t.Rows.Select(c => (c, 0)));
        if (t.Rows.Count == 0) rows.Add((new Cell[] { t.EmptyText }, 0));
        return Sheet(rows, t.Headers.Count);
    }

    private static string Sheet(List<(Cell[] Cells, int Style)> rows, int columns)
    {
        var sb = new StringBuilder("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetViews><sheetView workbookViewId=\"0\" rightToLeft=\"1\"/></sheetViews><cols>");
        sb.Append($"<col min=\"1\" max=\"{Math.Max(1, columns)}\" width=\"22\" customWidth=\"1\"/></cols><sheetData>");
        for (int r = 0; r < rows.Count; r++)
        {
            sb.Append($"<row r=\"{r + 1}\">");
            var (cells, style) = rows[r];
            for (int c = 0; c < cells.Length; c++)
            {
                var reference = ColumnName(c) + (r + 1);
                if (cells[c].Number is { } number)
                    sb.Append($"<c r=\"{reference}\" s=\"2\"><v>{number.ToString(CultureInfo.InvariantCulture)}</v></c>");
                else
                    // Inline strings are always text, so a value starting with "=" can never run as a formula.
                    sb.Append($"<c r=\"{reference}\" s=\"{style}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(cells[c].Text)}</t></is></c>");
            }
            sb.Append("</row>");
        }
        return sb.Append("</sheetData></worksheet>").ToString();
    }

    private static string ColumnName(int index)
    {
        var name = "";
        for (int n = index + 1; n > 0; n = (n - 1) / 26) name = (char)('A' + (n - 1) % 26) + name;
        return name;
    }

    private static List<string> UniqueNames(IEnumerable<string> raw)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var name in raw)
        {
            var clean = new string(name.Where(c => !"[]:*?/\\".Contains(c)).ToArray()).Trim();
            if (clean.Length > 31) clean = clean[..31].Trim();
            var candidate = clean.Length == 0 ? "Sheet" : clean;
            for (int i = 2; !used.Add(candidate); i++) candidate = $"{clean[..Math.Min(clean.Length, 27)]} {i}";
            result.Add(candidate);
        }
        return result;
    }

    private static string Escape(string text) =>
        SecurityElement.Escape(new string(text.Where(c => c is '\t' or '\n' or '\r' || c >= ' ' && c is not ('￾' or '￿')).ToArray())) ?? "";

    private static void Add(ZipArchive zip, string name, string xml)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        writer.Write(xml);
    }
}
