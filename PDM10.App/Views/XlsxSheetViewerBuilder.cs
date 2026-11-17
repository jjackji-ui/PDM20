using System.Data;
using System.Windows.Controls;
using ClosedXML.Excel;

namespace PDM10.App.Views;

// 사용자 요청 : Hst 화면의 Excel 보기(D)에서도 XlsxViewerWindow(팝업)와 똑같은 방식(ClosedXML로 시트별
// DataGrid)으로 보여줘야 해서, 시트 빌드 로직을 공용 헬퍼로 뽑아 팝업 창과 화면 내 임베드 양쪽에서 재사용한다.
public static class XlsxSheetViewerBuilder
{
    public static void PopulateTabs(TabControl tabs, string xlsxPath)
    {
        tabs.Items.Clear();
        using var wb = new XLWorkbook(xlsxPath);
        foreach (var ws in wb.Worksheets)
        {
            var range = ws.RangeUsed();
            var table = new DataTable();
            if (range != null)
            {
                int colCount = range.ColumnCount();
                for (int c = 1; c <= colCount; c++) table.Columns.Add(ColumnLetter(c));
                foreach (var row in range.RowsUsed())
                {
                    var dr = table.NewRow();
                    for (int c = 1; c <= colCount; c++) dr[c - 1] = row.Cell(c).GetFormattedString();
                    table.Rows.Add(dr);
                }
            }

            var grid = new DataGrid
            {
                ItemsSource = table.DefaultView,
                IsReadOnly = true,
                AutoGenerateColumns = true,
                CanUserAddRows = false,
                HeadersVisibility = DataGridHeadersVisibility.Column,
            };
            tabs.Items.Add(new TabItem { Header = ws.Name, Content = grid });
        }
    }

    private static string ColumnLetter(int col)
    {
        string s = "";
        while (col > 0)
        {
            int rem = (col - 1) % 26;
            s = (char)('A' + rem) + s;
            col = (col - 1) / 26;
        }
        return s;
    }
}
