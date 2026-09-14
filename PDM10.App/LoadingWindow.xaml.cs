using System.Threading.Tasks;
using System.Windows;

namespace PDM10.App;

public partial class LoadingWindow : Window
{
    // 사용자 요청 : 메시지가 너무 빨리 바뀌어(실제 작업이 순식간에 끝나는 단계, 또는 종료 시 가스 배출처럼
    // 짧은 간격으로 계속 갱신되는 단계) 읽을 새 없이 지나가는 문제를 막는다. Report()는 최신 값만 저장해두고
    // 즉시 반환해(호출한 쪽의 다음 로딩 작업이 화면 표시를 기다리지 않고 곧바로 이어서 진행된다) 화면
    // 쪽에서만 별도로 현재 메시지를 최소 1초간 보여준 뒤에야 그 시점의 "최신" 값으로 넘어간다(그 사이
    // 여러 번 갱신됐어도 중간 값은 건너뛴다 - 그렇지 않으면 짧은 간격으로 계속 갱신되는 단계(가스 배출 등)에서
    // 화면만 실제 작업보다 한참 뒤늦게 따라가게 된다).
    private (double Percent, string Message)? _next;
    private bool _isShowing;

    public LoadingWindow()
    {
        InitializeComponent();
    }

    public void Report(double percent, string message)
    {
        _next = (percent, message);
        if (!_isShowing) _ = PumpAsync();
    }

    private async Task PumpAsync()
    {
        _isShowing = true;
        while (_next.HasValue)
        {
            var (percent, message) = _next.Value;
            _next = null;
            ProgressBar.Value = percent;
            StatusText.Text = message;
            await Task.Delay(1000);
        }
        _isShowing = false;
    }

    // 사용자 요청 : 마지막 메시지도 최소 1초는 보여준 뒤에 로딩창을 닫아야 하므로, 닫기 전에 호출해 대기한다.
    public async Task WaitUntilIdleAsync()
    {
        while (_isShowing || _next.HasValue)
            await Task.Delay(50);
    }
}
