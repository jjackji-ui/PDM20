using System.IO;
using System.Linq;
using System.Windows.Threading;

namespace PDM10.App.Services;

// 사용자 요청 : USB(C/D를 제외한 드라이브)를 꽂으면 자동으로 Hst 화면으로 이동해 "USB로 복사" 창을
// 띄운다(AppState.UsbInserted 이벤트로 알림). D 드라이브는 이 장비의 내부 저장소(D:\System/Result/
// Recipe)라 제외한다. 2초 간격으로 DriveInfo만 가볍게 조회하므로 RS-485/ARIO 폴링과는 무관하다.
public static class UsbWatcher
{
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private static HashSet<string> _knownDrives = new();
    private static bool _started;

    public static void Start()
    {
        if (_started) return;
        _started = true;
        _knownDrives = CurrentUsbDriveNames();
        Timer.Tick += (_, _) => CheckForNewUsb();
        Timer.Start();
    }

    private static HashSet<string> CurrentUsbDriveNames() =>
        DriveInfo.GetDrives().Where(IsUsbCandidate).Select(d => d.Name).ToHashSet();

    private static bool IsUsbCandidate(DriveInfo d)
    {
        if (!d.IsReady || d.DriveType != DriveType.Removable) return false;
        char letter = char.ToUpperInvariant(d.Name[0]);
        return letter != 'C' && letter != 'D';
    }

    private static void CheckForNewUsb()
    {
        var current = CurrentUsbDriveNames();
        bool hasNewDrive = current.Except(_knownDrives).Any();
        _knownDrives = current;
        if (hasNewDrive) AppState.Instance.RaiseUsbInserted();
    }
}
