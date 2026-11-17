using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PDM10.App.Services;
using PDM10.App.ViewModels;

namespace PDM10.App.Views;

public partial class RcpView : UserControl
{
    private readonly RcpViewModel _vm = new();
    private bool _capsOn;

    public RcpView()
    {
        InitializeComponent();
        // UserControl 자체의 DataContext는 부모(MainWindow)에서 상속받아 Visibility 바인딩에
        // 쓰이므로 건드리지 않고, 내부 콘텐츠 루트에만 화면 전용 ViewModel을 지정한다.
        Root.DataContext = _vm;
        // 사용자 요청: userC_Rcp는 항상 mainWin의 현재 recipe를 보여준다 - 화면이 다시 보일 때마다 리로드.
        // 화면에 다시 들어올 때는 항상 logo_660 기본 화면부터 시작한다(이전 방문 때 입력하다 나간
        // 상태가 남아있지 않도록).
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) { _vm.ReloadFromAppState(); _vm.KeyboardNeeded = false; } };

        // 사용자 요청 : '+'로 블록을 추가하면 새 블록의 온도 텍스트박스에 바로 포커스(전체 선택은
        // RcpTextBox_GotFocus가 처리)한다. Add 직후에는 ItemsControl이 아직 새 컨테이너를 만들지
        // 않았을 수 있어(비동기 레이아웃), Loaded 우선순위로 한 박자 늦춰 컨테이너가 생긴 뒤 찾는다.
        _vm.BlockAdded += block => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (BlockTabs.ItemContainerGenerator.ContainerFromItem(block) is not DependencyObject container) return;
            if (FindVisualChild<TextBox>(container, "TbRcpTemp") is { } tempBox) tempBox.Focus();
        }), DispatcherPriority.Loaded);

        // 사용자 요청 : Main 측정 중에는 Recipe 화면을 보기만 하고 조작은 못 하게 막는다(수행중인
        // 작업과 충돌 방지). Root의 DataContext가 AppState가 아니라 RcpViewModel이라 XAML에서
        // 바로 바인딩할 수 없어, 코드비하인드에서 AppState.IsMainWorking 변경을 직접 구독한다.
        Root.IsEnabled = AppState.Instance.IsIdle;
        AppState.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppState.IsIdle)) Root.IsEnabled = AppState.Instance.IsIdle;
        };
    }

    // Dry/Wet 토글은 IsChecked 두 방향 바인딩만으로는 Command를 안정적으로 함께 걸기 애매해
    // (ToggleButton 내부에서 IsChecked가 먼저 갱신된 뒤 Click이 올라오는 순서를 그대로 이용)
    // 코드비하인드에서 정렬을 명시적으로 호출한다.
    private void TogRcpDw_Click(object sender, RoutedEventArgs e) => _vm.SortBlocksCommand.Execute(null);

    // agents.md/hw.md TM-22CB 범위(30~80도) : 양의 정수만 허용, 벗어나면 팝업 후 범위로 clamp.
    private void TbRcpTemp_LostFocus(object sender, RoutedEventArgs e)
    {
        var tb = (TextBox)sender;
        // 형식이 살짝 어긋나도(예: "50.5", "-10") 가능한 값은 살려서 반올림/clamp로 복구한다 -
        // 정규식이 먼저 실패해 TryParse를 아예 안 해버리면 사소한 실수도 최솟값(30)으로 리셋돼버린다.
        double.TryParse(tb.Text, out double raw);
        int t = (int)Math.Round(raw);
        bool valid = Regex.IsMatch(tb.Text, @"^\d+$") && t >= 30 && t <= 80;
        if (!valid)
        {
            CustomMessageBox.Show("온도는 30도에서 80도 사이의 정수로 입력하세요.", "TbRcpTemp", MessageBoxButton.OK, MessageBoxImage.Warning);
            t = Math.Clamp(t <= 0 ? 30 : t, 30, 80);
        }
        if (tb.DataContext is RecipeBlockDisplay block) block.Temperature = t;
        tb.Text = t.ToString();
    }

    // 압력은 0.1~9.5bar, 소수 첫째자리까지만 허용 - 벗어나거나 형식이 다르면 팝업 후 범위/자릿수로 보정.
    // 내부 모든 압력의 최소/최대는 이 범위(0.1~9.5bar)를 따른다(사용자 요청).
    private void TbRcpPres_LostFocus(object sender, RoutedEventArgs e)
    {
        var tb = (TextBox)sender;
        // 형식이 살짝 어긋나도(예: "5.55") 가능한 값은 살려서 반올림/clamp로 복구한다 -
        // 정규식이 먼저 실패해 TryParse를 아예 안 해버리면 사소한 실수도 최솟값(0.1)으로 리셋돼버린다.
        double.TryParse(tb.Text, out double p);
        bool valid = Regex.IsMatch(tb.Text, @"^\d+(\.\d)?$") && p >= 0.1 && p <= 9.5;
        if (!valid)
        {
            CustomMessageBox.Show("압력은 0.1bar에서 9.5bar 사이, 소수 첫째자리까지만 입력하세요.", "TbRcpPres", MessageBoxButton.OK, MessageBoxImage.Warning);
            p = Math.Clamp(p <= 0 ? 0.1 : Math.Round(p, 1), 0.1, 9.5);
        }
        if (tb.DataContext is RecipeBlockDisplay block) block.Pressure = p;
        tb.Text = p.ToString("0.#");
    }

    // 사용자 요청 : Cell Volume 화면 입력/표시 단위는 ml(10보다 큰 양수, 소수점 5자리까지 입력 가능) -
    // 내부 저장/계산은 dm³ 그대로이며 RcpViewModel.CellVolumeMl이 환산을 전담한다. 벗어나거나 형식이
    // 다르면 팝업 후 보정.
    private void TbRcpCellVolume_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsManualCellType) return;
        var tb = (TextBox)sender;
        double.TryParse(tb.Text, out double v);
        bool valid = Regex.IsMatch(tb.Text, @"^\d+(\.\d+)?$") && v > 10;
        if (!valid)
        {
            CustomMessageBox.Show("Cell Volume은 10보다 큰 값을 입력하세요.", "TbRcpCellVolume", MessageBoxButton.OK, MessageBoxImage.Warning);
            v = v > 10 ? v : 20;
        }
        _vm.CellVolumeMl = v;
        tb.Text = v.ToString("0.#####");
    }

    // 사용자 요청 : MBR Thickness는 0보다 큰 값, 소수점 5자리까지 입력 가능 - 벗어나거나 형식이 다르면
    // 팝업 후 보정.
    private void TbRcpMbrT_LostFocus(object sender, RoutedEventArgs e)
    {
        var tb = (TextBox)sender;
        double.TryParse(tb.Text, out double v);
        bool valid = Regex.IsMatch(tb.Text, @"^\d+(\.\d+)?$") && v > 0;
        if (!valid)
        {
            CustomMessageBox.Show("MBR Thickness는 0보다 큰 값을 입력하세요.", "TbRcpMbrT", MessageBoxButton.OK, MessageBoxImage.Warning);
            v = v > 0 ? v : 1;
        }
        _vm.ThicknessUm = v;
        tb.Text = v.ToString("0.#####");
    }

    // 사용자 요청 : MBR Diameter는 0보다 큰 값, 소수점 5자리까지 입력 가능 - 벗어나거나 형식이 다르면
    // 팝업 후 보정. (구) 15/25/50mm 명목 규격 보정은 제거됨 - 입력값을 항상 실측 지름으로 그대로 쓴다.
    private void TbRcpMbrD_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsManualCellType) return;
        var tb = (TextBox)sender;
        double.TryParse(tb.Text, out double v);
        bool valid = Regex.IsMatch(tb.Text, @"^\d+(\.\d+)?$") && v > 0;
        if (!valid)
        {
            CustomMessageBox.Show("MBR Diameter는 0보다 큰 값을 입력하세요.", "TbRcpMbrD", MessageBoxButton.OK, MessageBoxImage.Warning);
            v = v > 0 ? v : 1;
        }
        _vm.DiameterMm = v;
        tb.Text = v.ToString("0.#####");
    }

    // 사용자 요청 : 텍스트박스를 누르면(포커스를 받으면) 기존 글자를 전부 선택한 상태로 시작한다.
    // GotFocus 시점에 바로 SelectAll()을 부르면 마우스/터치 클릭 자체가 캐럿 위치를 다시 잡으며 선택을
    // 풀어버리는 WPF의 알려진 동작이 있어, 이번 클릭 처리가 다 끝난 뒤(Dispatcher.BeginInvoke)로 미룬다.
    private void RcpTextBox_GotFocus(object sender, RoutedEventArgs e)
    {
        // 사용자 요청 : recipe 블록이나 변수 입력란에 포커스가 가면(키보드가 필요한 시점) cell.pcs
        // 정보 오버레이는 자동으로 닫고 키보드를 보여준다(그 외에는 logo_660 기본 화면).
        _vm.CellInfoVisible = false;
        _vm.KeyboardNeeded = true;
        var tb = (TextBox)sender;
        tb.Dispatcher.BeginInvoke(new Action(() => tb.SelectAll()));
    }

    // 사용자 요청 : 입력란에서 포커스가 빠지면(입력이 끝나면) 키보드를 내리고 기본 logo_660 화면으로
    // 돌아간다. RcpTextBox 스타일의 EventSetter로 모든 텍스트박스에 공통 적용된다 - 개별 텍스트박스의
    // 검증용 LostFocus 핸들러(TbRcpTemp_LostFocus 등)와 함께(멀티캐스트) 호출된다.
    private void RcpTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _vm.KeyboardNeeded = false;
    }

    // pn_Keypad(img/keyboard.png) 위의 투명 버튼 클릭 -> 현재 키보드 포커스를 쥐고 있는 TextBox에 입력.
    // 키패드 버튼들은 Focusable=False라 클릭해도 포커스가 넘어가지 않으므로 Keyboard.FocusedElement가
    // 그대로 대상 TextBox를 가리킨다.
    private void KeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (Keyboard.FocusedElement is not TextBox tb) return;
        var key = (string)((Button)sender).Content;

        switch (key)
        {
            case "BACKSPACE":
                if (tb.SelectionLength > 0)
                {
                    tb.Text = tb.Text.Remove(tb.SelectionStart, tb.SelectionLength);
                    tb.CaretIndex = tb.SelectionStart;
                }
                else if (tb.CaretIndex > 0)
                {
                    int i = tb.CaretIndex;
                    tb.Text = tb.Text.Remove(i - 1, 1);
                    tb.CaretIndex = i - 1;
                }
                break;
            case "ENTER":
                MoveFocus(tb);
                break;
            case "SHIFT":
                _capsOn = !_capsOn;
                ImgKeyboard.Source = new BitmapImage(new Uri(_capsOn ? "/img/keyboard_up.png" : "/img/keyboard_low.png", UriKind.Relative));
                break;
            case "SPACE":
                InsertAtCaret(tb, " ");
                break;
            default:
                InsertAtCaret(tb, _capsOn ? key.ToUpperInvariant() : key);
                break;
        }
    }

    private static void InsertAtCaret(TextBox tb, string text)
    {
        int caret = tb.CaretIndex;
        if (tb.SelectionLength > 0)
        {
            tb.Text = tb.Text.Remove(tb.SelectionStart, tb.SelectionLength);
            caret = tb.SelectionStart;
        }
        tb.Text = tb.Text.Insert(caret, text);
        tb.CaretIndex = caret + text.Length;
    }

    private static void MoveFocus(TextBox tb)
        => tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));

    // 새 블록 컨테이너(ContentPresenter) 아래 시각 트리를 훑어 AutomationId로 대상 컨트롤을 찾는다 -
    // DataTemplate 안이라 XAML에서 x:Name으로 직접 접근할 수 없다.
    private static T? FindVisualChild<T>(DependencyObject root, string automationId) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && AutomationProperties.GetAutomationId(match) == automationId) return match;
            if (FindVisualChild<T>(child, automationId) is { } found) return found;
        }
        return null;
    }
}
