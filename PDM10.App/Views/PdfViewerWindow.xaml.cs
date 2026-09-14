using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace PDM10.App.Views;

// 사용자 요청 : PDF 리더가 설치되지 않은 PC에서도 저장한 PDF를 볼 수 있도록, WebView2(Windows에 기본
// 포함되는 경우가 많은 Edge 런타임)로 앱 안에서 바로 보여준다. WebView2 런타임이 없는 예외적인 경우에는
// 안내 메시지를 보여주고, 혹시 다른 PDF 리더가 연결되어 있으면 그걸로 여는 것을 시도한다. 팝업은 OS
// 표시줄 없이 자체 헤더(드래그 이동/닫기)만 두고, 문구는 영어로 쓴다.
public partial class PdfViewerWindow : Window
{
    private readonly string _pdfPath;

    public PdfViewerWindow(string pdfPath)
    {
        InitializeComponent();
        _pdfPath = pdfPath;
        string fileName = System.IO.Path.GetFileName(pdfPath);
        Title = fileName;
        HeaderText.Text = fileName;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await Browser.EnsureCoreWebView2Async();
            Browser.CoreWebView2.Navigate(new Uri(_pdfPath).AbsoluteUri);
        }
        catch (Exception ex)
        {
            Browser.Visibility = Visibility.Collapsed;
            ErrorText.Visibility = Visibility.Visible;
            ErrorText.Text =
                "This PC is missing the WebView2 runtime needed to preview PDF files.\n" +
                $"({ex.Message})\n\n" +
                "Trying to open it with another installed PDF program instead.";
            try { Process.Start(new ProcessStartInfo(_pdfPath) { UseShellExecute = true }); }
            catch { /* 연결된 PDF 프로그램도 없음 - 위 안내 문구만 표시 */ }
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
