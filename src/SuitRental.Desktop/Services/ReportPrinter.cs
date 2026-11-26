using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using SuitRental.Application;
using SuitRental.Desktop.ViewModels;

namespace SuitRental.Desktop.Services;

/// <summary>Lays a report out as a right-to-left document and sends it to any printer,
/// including "Microsoft Print to PDF" for a PDF copy. Windows shapes the Arabic text.</summary>
public sealed class ReportPrinter : IReportPrinter
{
    private static readonly Brush Navy = new SolidColorBrush(Color.FromRgb(0x20, 0x3B, 0x53));
    private static readonly Brush Line = new SolidColorBrush(Color.FromRgb(0xE5, 0xE9, 0xED));

    public bool Print(ReportDocument report, string shopName)
    {
        var dialog = new PrintDialog();
        dialog.PrintTicket.PageOrientation = PageOrientation.Landscape;
        if (dialog.ShowDialog() != true) return false;

        var document = new FlowDocument
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = (FontFamily)System.Windows.Application.Current.FindResource("AppFont"),
            FontSize = 11,
            PagePadding = new Thickness(36),
            PageWidth = dialog.PrintableAreaWidth,
            PageHeight = dialog.PrintableAreaHeight,
            ColumnWidth = double.MaxValue
        };

        document.Blocks.Add(Text(shopName, 12, Brushes.Gray));
        document.Blocks.Add(Text(report.Title, 20, Navy, FontWeights.Bold));
        document.Blocks.Add(Text($"{report.Period}  ·  طُبع {Ar.DateTimeText(DateTime.Now)}", 11, Brushes.Gray));

        var metrics = NewTable(2);
        foreach (var m in report.Metrics) metrics.RowGroups[0].Rows.Add(Row(new[] { m.Label, m.Value }, false));
        document.Blocks.Add(metrics);

        foreach (var t in report.Tables)
        {
            document.Blocks.Add(Text(t.Title, 14, Navy, FontWeights.Bold));
            if (t.Rows.Count == 0) { document.Blocks.Add(Text(t.EmptyText, 11, Brushes.Gray)); continue; }
            var table = NewTable(t.Headers.Count);
            table.RowGroups[0].Rows.Add(Row(t.Headers, true));
            foreach (var cells in t.Rows) table.RowGroups[0].Rows.Add(Row(cells.Select(c => c.Text), false));
            document.Blocks.Add(table);
        }

        dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, report.Title);
        return true;
    }

    private static Paragraph Text(string text, double size, Brush brush, FontWeight? weight = null) =>
        new(new Run(text)) { FontSize = size, Foreground = brush, FontWeight = weight ?? FontWeights.Normal, Margin = new Thickness(0, 6, 0, 2) };

    private static Table NewTable(int columns)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 4, 0, 10) };
        for (int i = 0; i < columns; i++) table.Columns.Add(new TableColumn());
        table.RowGroups.Add(new TableRowGroup());
        return table;
    }

    private static TableRow Row(IEnumerable<string> values, bool header)
    {
        var row = new TableRow();
        if (header) { row.Background = Navy; row.Foreground = Brushes.White; row.FontWeight = FontWeights.SemiBold; }
        foreach (var value in values)
            row.Cells.Add(new TableCell(new Paragraph(new Run(value)))
            {
                Padding = new Thickness(6, 3, 6, 3), BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1)
            });
        return row;
    }
}
