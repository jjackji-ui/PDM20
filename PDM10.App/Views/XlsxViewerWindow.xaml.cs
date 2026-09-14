using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClosedXML.Excel;

namespace PDM10.App.Views;

// 사용자 요청 : 엑셀이 설치되지 않은 PC에서도 저장한 xlsx를 볼 수 있도록, ClosedXML로 직접 읽어
// 시트별 DataGrid로 앱 안에서 보여준다(외부 프로그램/설치 불필요). 팝업은 OS 표시줄 없이 자체
// 헤더(드래그 이동/닫기)만 두고, 문구는 영어로 쓴다.
public partial class XlsxViewerWindow : Window
{
    public XlsxViewerWindow(string xlsxPath)
    {
        InitializeComponent();
        string fileName = System.IO.Path.GetFileName(xlsxPath);
        Title = fileName;
        HeaderText.Text = fileName;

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
            SheetTabs.Items.Add(new TabItem { Header = ws.Name, Content = grid });
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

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
