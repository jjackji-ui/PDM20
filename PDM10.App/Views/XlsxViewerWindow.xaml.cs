using System.Windows;
using System.Windows.Input;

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
        // 사용자 요청 : Hst 화면의 Excel 보기(D)와 시트 빌드 로직을 공유한다.
        XlsxSheetViewerBuilder.PopulateTabs(SheetTabs, xlsxPath);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
