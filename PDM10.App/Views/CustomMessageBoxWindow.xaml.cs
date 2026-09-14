using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PDM10.App.Views;

// 사용자 요청 : MessageBox.Show(OS 표시줄 포함)를 DT 화면의 하드웨어 설정 팝업과 같은 스타일
// (흰색 둥근 카드, 표시줄 없음)로 통일한다. 기존 MessageBox.Show 호출부는 그대로 두고 호출
// 대상만 CustomMessageBox.Show로 바꿀 수 있도록 동일한 인자/반환 타입(MessageBoxButton/
// MessageBoxImage/MessageBoxResult)을 그대로 사용한다.
public partial class CustomMessageBoxWindow : Window
{
    public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;

    private MessageBoxResult _escapeResult = MessageBoxResult.None;
    private MessageBoxResult _defaultResult = MessageBoxResult.None;

    public CustomMessageBoxWindow(string message, string caption, MessageBoxButton button, MessageBoxImage icon)
    {
        InitializeComponent();

        CaptionText.Text = caption;
        CaptionText.Visibility = string.IsNullOrEmpty(caption) ? Visibility.Collapsed : Visibility.Visible;
        CaptionText.Foreground = new SolidColorBrush(IconColor(icon));
        MessageText.Text = message;

        BuildButtons(button);
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private static Color IconColor(MessageBoxImage icon) => icon switch
    {
        MessageBoxImage.Error => (Color)ColorConverter.ConvertFromString("#C0392B"),
        MessageBoxImage.Warning => (Color)ColorConverter.ConvertFromString("#CC8800"),
        MessageBoxImage.Question => (Color)ColorConverter.ConvertFromString("#2255AA"),
        MessageBoxImage.Information => (Color)ColorConverter.ConvertFromString("#2255AA"),
        _ => (Color)ColorConverter.ConvertFromString("#333333"),
    };

    // 표준 Windows MessageBox와 동일한 왼쪽->오른쪽 버튼 순서(Yes/OK가 가장 왼쪽) + 기본색은
    // 앱 기존 팝업들과 통일(주 동작=파랑 #2255CC, 보조/취소=회색 #DDDDDD).
    private void BuildButtons(MessageBoxButton button)
    {
        switch (button)
        {
            case MessageBoxButton.OK:
                AddButton("OK", MessageBoxResult.OK, primary: true);
                _defaultResult = _escapeResult = MessageBoxResult.OK;
                break;
            case MessageBoxButton.OKCancel:
                AddButton("OK", MessageBoxResult.OK, primary: true);
                AddButton("Cancel", MessageBoxResult.Cancel, primary: false);
                _defaultResult = MessageBoxResult.OK;
                _escapeResult = MessageBoxResult.Cancel;
                break;
            case MessageBoxButton.YesNo:
                AddButton("Yes", MessageBoxResult.Yes, primary: true);
                AddButton("No", MessageBoxResult.No, primary: false);
                _defaultResult = MessageBoxResult.Yes;
                _escapeResult = MessageBoxResult.No;
                break;
            case MessageBoxButton.YesNoCancel:
                AddButton("Yes", MessageBoxResult.Yes, primary: true);
                AddButton("No", MessageBoxResult.No, primary: false);
                AddButton("Cancel", MessageBoxResult.Cancel, primary: false);
                _defaultResult = MessageBoxResult.Yes;
                _escapeResult = MessageBoxResult.Cancel;
                break;
        }
    }

    private void AddButton(string text, MessageBoxResult result, bool primary)
    {
        var btn = new Button
        {
            Content = text,
            Width = 90,
            Height = 34,
            Margin = new Thickness(8, 0, 0, 0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(primary ? "#2255CC" : "#DDDDDD")),
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(primary ? "#FFFFFF" : "#333333")),
        };
        btn.Click += (_, _) => { Result = result; Close(); };
        ButtonPanel.Children.Add(btn);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Result = _escapeResult; Close(); }
        else if (e.Key == Key.Enter) { Result = _defaultResult; Close(); }
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();
}

// 기존 MessageBox.Show(text, caption, button, icon) 호출부를 최소 수정(호출 대상 이름만 교체)으로
// 옮길 수 있도록 동일한 시그니처의 정적 Show를 제공한다.
public static class CustomMessageBox
{
    public static MessageBoxResult Show(string messageBoxText) =>
        Show(messageBoxText, "", MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(string messageBoxText, string caption) =>
        Show(messageBoxText, caption, MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(string messageBoxText, string caption, MessageBoxButton button) =>
        Show(messageBoxText, caption, button, MessageBoxImage.None);

    public static MessageBoxResult Show(string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon)
    {
        var win = new CustomMessageBoxWindow(messageBoxText, caption, button, icon);

        // App.xaml.cs의 이중 실행 확인처럼 MainWindow가 아직 없는 시점(OnStartup 최초)에도 호출되므로,
        // Owner를 지정할 수 있을 때만 지정하고 그렇지 않으면 화면 중앙에 띄운다.
        var owner = Application.Current?.MainWindow;
        if (owner != null && owner.IsLoaded && !ReferenceEquals(owner, win))
            win.Owner = owner;
        else
            win.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        win.ShowDialog();
        return win.Result;
    }
}
