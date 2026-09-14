
/// <summary>
/// 설비 하드웨어 파라미터 통합 정의 (ARIO 리모트 I/O + TM2 온도조절기 + DM420PR 모터 드라이버)
///
/// 구성 장비:
///   - Autonics ARIO-C-MT      : Modbus TCP 커플러
///   - Autonics ARIO-S-AI02C2  : 아날로그 입력 모듈 (전류, 2채널) - Slot 1
///   - Autonics ARIO-S-DI04N   : 디지털 입력 모듈 (4점, NPN)      - Slot 2
///   - Autonics ARIO-S-DO08N   : 디지털 출력 모듈 (8점, NPN)      - Slot 3
///   - Autonics TM2-22CB       : 온도조절기 (Modbus RTU)
///   - Stepperonline DM420PR   : 스텝모터 드라이버 (Modbus RTU)
///   - WIKA A-10 : 압력 센서 4~20mA, 0~16bar 
///
/// 검증/참고 자료:
///   - ARIO.csv (레지스터 맵 실측)
///   - TM2.csv (DAQMaster 파라미터 익스포트, 2026-07-14)
///   - MWA-TMC1-V2.1-KO_W.pdf (Autonics TM Series 통신 매뉴얼) - TM2 레지스터 주소 출처
///   - Stepperonline DM420PR 커맨드 로그 (소프트웨어 V1.2.7)
///
/// 주요 결정 사항:
///   1. DI 모듈은 NPN(ARIO-S-DI04N)으로 통일. 레지스터 주소·비트 배치는 N/P 타입과
///      무관하게 동일합니다.
///   2. TM2-22CB와 DM420PR는 같은 RS485 버스(같은 COM 포트)를 공유할 수 있도록
///      9600bps, Stop Bit 1로 통일했습니다. (실제 장비 설정도 이미 변경 완료됨:
///      TM2-22CB Stop Bit 2→1, DM420PR 통신속도 19200→9600bps — 2026-07-28 현장 조치 완료)
///   3. DM420PR_Params는 기존 별도 파일(DM420PR_Params.cs)에서 이 파일로 이동했습니다.
///      (기존 DM420PR_Params.cs 파일은 삭제 - 동일 네임스페이스에 같은 클래스가
///      중복 정의되면 빌드 에러가 나기 때문)
///      DM420PR.cs 등 기존 코드는 수정 없이 그대로 DM420PR_Params를 참조합니다.
///
/// 다른 프로그램에서 일부만 필요하다면 static class 단위(ARIO / TM2_22CB /
/// DM420PR_Params)로 잘라서 복사해도 무방합니다.
/// </summary>

    // ============================================================================
    // 1. ARIO 시리즈 (Autonics Modbus TCP 리모트 I/O)
    //    구성: C-MT(TCP 커플러) - Slot1 AI02C2 - Slot2 DI04N - Slot3 DO08N
    //    ARIO.csv 레지스터 맵 실측 기준
    // ============================================================================
    public static class ARIO
    {
        /// <summary>
        /// C-MT: Modbus TCP 커플러 통신 설정.
        /// IP 주소는 설비마다(네트워크 환경마다) 다르게 할당되므로 상수로 정의하지 않습니다.
        /// 실제 TCP 클라이언트 생성 코드에서 IP는 별도로 지정하세요.
        /// (구현: IP/Port/RS-485 COM/Cell Volume은 실행 폴더의 hwconfig.txt에 저장하며,
        ///  userC_DT 좌상단 설정 아이콘 팝업에서 편집한다. sw.md 참고.)
        /// </summary>
        public static class CMT
        {
            public const int  DefaultPort = 502; // Modbus TCP 표준 포트 (기본값, 변경 시 커플러 설정 확인)
            public const byte UnitId      = 1;   // MBAP 헤더 Unit Identifier 기본값 - 커플러 웹 설정 페이지에서 실제값 확인 필요
        }

        /// <summary>
        /// Slot 1: AI02C2 - 아날로그 입력 모듈 (전류, 2채널)
        /// Function Code 04 (Read Input Registers) 영역 - ARIO.csv 상 3xxxxx(입력 레지스터) 대역
        /// [구현 필요] ModbusTcp 클라이언트에 FC04(Read Input Registers) 지원이 필요합니다.
        ///   REG_CH1/REG_CH2(Slot1 AI), DI04N.REG(Slot2 DI)가 모두 FC04 영역이며,
        ///   현재값을 읽지 못하면 m_dTankP/m_dCellP/m_bDI01~04를 갱신할 수 없어
        ///   Loading·Work Start의 압력/도어/비상/펌프워터 체크가 전부 동작하지 않습니다.
        /// </summary>
        public static class AI02C2
        {
            public const ushort REG_CH1 = 0x07D1; // Modicon 주소 302001 : Channel 1 측정값 (16bit, R)
            public const ushort REG_CH2 = 0x07D2; // Modicon 주소 302002 : Channel 2 측정값 (16bit, R)

            // 전류(mA) → 압력(bar) 물리량 매핑은 선형으로 확정: 4mA=0bar, 20mA=16bar
            public const double PressureAt4mA_bar  = 0.0;  // 4mA  = 0bar
            public const double PressureAt20mA_bar = 16.0; // 20mA = 16bar

            // raw 16bit 레지스터값이 4~20mA 구간을 몇 count로 표현하는지는 AI02C2 모듈
            // 매뉴얼/실측으로 확인되지 않았으므로(모듈에 decimal point 설정이 있다면
            // 그 설정값에 따라 달라짐), 필요 이상으로 큰 임의값을 가정하는 대신
            // "소수 둘째자리(0.01bar) 표현에 필요한 최소 count"로 최소 스케일을 채택한다.
            // 0~16bar를 0.01bar 단위로 표현하려면 최소 1600 count(=16/0.01)면 충분하다.
            public const double RawAt4mA  = 0;      // 4mA = 0 count
            public const double RawAt20mA = 1600;   // 20mA = 1600 count (0.01bar 분해능 기준 최소값)

            // 환산식: bar = (raw - RawAt4mA) / (RawAt20mA - RawAt4mA) * (PressureAt20mA_bar - PressureAt4mA_bar)
            //            = raw / 100.0  (위 최소 스케일 채택 시 정확히 100으로 나누기와 동일)
            //         결과값은 소수 둘째자리로 반올림 (io.md/sw.md 요구사항)
            // [확인 필요] 위 1600은 실측이 아니라 "최소 요구 분해능" 기준으로 채택한 가정값이다.
            // AI02C2 모듈에 raw 출력 스케일/decimal point를 설정하는 항목이 있다면 그 값을
            // 1600(또는 그 배수)으로 맞추고, 설정할 수 없는 고정 스케일 모듈이라면 실제
            // raw count를 압력 게이지와 대조 실측하여 이 두 상수를 교체할 것.
        }

        /// <summary>
        /// Slot 2: DI04N - 디지털 입력 모듈 (4점, NPN)
        /// Function Code 04 (Read Input Registers) 영역 - ARIO.csv 상 3xxxxx(입력 레지스터) 대역
        /// </summary>
        public static class DI04N
        {
            public const ushort REG = 0x07D3; // Modicon 주소 302003 : 입력 상태 레지스터 (16bit, R)

            // 비트 배치 (레지스터 상위→하위 순: F E D C B A 9 8 7 6 5 4 3 2 1 0)
            // ARIO.csv 실측 기준 P1~P4는 bit8~bit11에 위치, 그 외 비트는 공란(미사용/예약)
            public const ushort MASK_P1 = 0x0100; // bit8
            public const ushort MASK_P2 = 0x0200; // bit9
            public const ushort MASK_P3 = 0x0400; // bit10
            public const ushort MASK_P4 = 0x0800; // bit11

            // 사용 예: bool p1On = (value & MASK_P1) != 0;
        }

        /// <summary>
        /// Slot 3: DO08N - 디지털 출력 모듈 (8점, NPN)
        /// Function Code 06/16 (Write Holding Register) 영역 - ARIO.csv 상 4xxxxx(홀딩 레지스터) 대역
        /// </summary>
        public static class DO08N
        {
            public const ushort REG = 0x07D1; // Modicon 주소 402001 : 출력 제어 레지스터 (16bit, W)

            // 비트 배치 (레지스터 상위→하위 순: F E D C B A 9 8 7 6 5 4 3 2 1 0)
            // ARIO.csv 실측 기준 P1~P8은 bit8~bit15에 위치, bit0~7은 미사용(예약)
            public const ushort MASK_P1 = 0x0100; // bit8
            public const ushort MASK_P2 = 0x0200; // bit9
            public const ushort MASK_P3 = 0x0400; // bit10
            public const ushort MASK_P4 = 0x0800; // bit11
            public const ushort MASK_P5 = 0x1000; // bit12
            public const ushort MASK_P6 = 0x2000; // bit13
            public const ushort MASK_P7 = 0x4000; // bit14
            public const ushort MASK_P8 = 0x8000; // bit15

            // 사용 예: ushort outVal = MASK_P1 | MASK_P3; // P1, P3만 ON
        }
    }

    // ============================================================================
    // 2. TM2-22CB (Autonics 온도조절기, Modbus RTU)
    //    기존 ModbusRtu.cs(FC03/FC06)를 그대로 재사용 가능 (RS485 RTU 방식)
    //    레지스터 주소 출처: MWA-TMC1-V2.1-KO_W.pdf 3.3~3.4절, TM2 컬럼 기준
    //    (TM2/TM4는 주소 체계가 다르므로 반드시 TM2 컬럼만 사용할 것)
    // ============================================================================
    public static class TM2_22CB
    {
        // ── RS485 통신 설정 ──────────────────────────────────────────────────
        public const int    BaudRate    = 9600;   // DM420PR와 버스 공유를 위해 9600bps로 통일
        public const int    DataBits    = 8;      // CSV에 별도 명시 없음 - Modbus RTU 표준값(8) 적용
        public const string Parity      = "None"; // CSV: Parity Bit = NONE
        public const int    StopBits    = 1;      // DM420PR와 버스 공유를 위해 1로 통일 (TM2 출하값 2 → 1로 현장 변경 완료, 2026-07-28)
        public const byte   UnitAddress = 2;      // CSV: Unit Address (Slave ID)

        // ── 타이밍 설정 (CSV: General 항목) ─────────────────────────────────────
        public const int RepeatIntervalMs = 1000; // CSV: Repeat Interval - 폴링 주기
        public const int FrameTimeMs      = 10;   // CSV: Frame Time
        public const int ResponseWaitMs   = 20;   // CSV: Response Waiting Time

        // ── 값 정의 ──────────────────────────────────────────────────────────
        public const ushort VAL_RUN     = 0;
        public const ushort VAL_STOP    = 1;
        public const ushort VAL_AUTO    = 0;
        public const ushort VAL_MANUAL  = 1;
        public const ushort VAL_MULTI_SV_0 = 0; // Multi SV No: 0=SV-0, 1=SV-1, 2=SV-2, 3=SV-3

        /// <summary>
        /// CH1 레지스터 주소. Holding Register (Func 03 읽기 / Func 06,16 쓰기) 영역이라
        /// 기존 ModbusRtu.cs로 바로 사용 가능합니다.
        /// PV(현재값)는 Input Register(Func 04) 영역이라 별도이며, ModbusRtu.cs에
        /// FC04가 아직 없어 현재는 읽을 수 없습니다 (아래 REG_PV 주석 참고).
        /// </summary>
        public static class CH1
        {
            public const ushort REG_SV          = 0x0000; // 400001 : 설정값(SV) 직접 읽기/쓰기
            public const ushort REG_HEATING_MV  = 0x0001; // 400002 : 가열측 조작량 (R)
            public const ushort REG_COOLING_MV  = 0x0002; // 400003 : 냉각측 조작량 (R)
            public const ushort REG_AUTO_MANUAL = 0x0003; // 400004 : 0=AUTO, 1=MANUAL
            public const ushort REG_RUN_STOP    = 0x0064; // 400101 : 0=RUN, 1=STOP
            public const ushort REG_MULTI_SV_NO = 0x0065; // 400102 : 0=SV-0 ~ 3=SV-3
            public const ushort REG_SV0         = 0x0066; // 400103 : SV-0 설정값
            public const ushort REG_SV1         = 0x0067; // 400104 : SV-1 설정값
            public const ushort REG_SV2         = 0x0068; // 400105 : SV-2 설정값
            public const ushort REG_SV3         = 0x0069; // 400106 : SV-3 설정값

            // PV(현재 측정값)는 Holding Register가 아니라 Input Register(Func 04) 영역입니다.
            // ModbusRtu.cs에 FC04가 구현되면 아래 주소로 읽으세요.
            public const ushort REG_PV = 0x03E8; // 301001 (Input Register, FC04)
        }

        /// <summary>
        /// CH2 레지스터 주소. 구성은 CH1과 동일하며 주소만 다릅니다.
        /// [미사용] 본 장비는 CH1 한 채널만 제어에 사용하고 CH2는 예비(스페어)로 둡니다.
        /// (agents.md, sw.md 참고 — 온도 제어 로직은 CH1 레지스터만 접근할 것)
        /// </summary>
        public static class CH2
        {
            public const ushort REG_SV          = 0x03E8; // 401001
            public const ushort REG_HEATING_MV  = 0x03E9; // 401002
            public const ushort REG_COOLING_MV  = 0x03EA; // 401003
            public const ushort REG_AUTO_MANUAL = 0x03EB; // 401004
            public const ushort REG_RUN_STOP    = 0x044C; // 401101
            public const ushort REG_MULTI_SV_NO = 0x044D; // 401102
            public const ushort REG_SV0         = 0x044E; // 401103
            public const ushort REG_SV1         = 0x044F; // 401104
            public const ushort REG_SV2         = 0x0450; // 401105
            public const ushort REG_SV3         = 0x0451; // 401106

            public const ushort REG_PV = 0x03EE; // 301007 (Input Register, FC04)
        }

        // ── 기본값 (TM2.csv, 2026-07-14 익스포트 기준) ───────────────────────────
        // 실제 레지스터 raw 값은 CH1/CH2 Dot(소수점 위치) 설정에 따라 스케일이 달라질 수
        // 있으므로, 아래는 화면/CSV에 표시된 공학단위(°C) 기준값입니다.
        public const double DefaultSV_CH1 = 20.0; // °C (CH1 SV-0)
        public const double DefaultSV_CH2 = 0.0;  // °C (CH2 SV-0)
        public const ushort DefaultRunStop_CH1    = VAL_RUN;
        public const ushort DefaultRunStop_CH2    = VAL_RUN;
        public const ushort DefaultAutoManual_CH1 = VAL_AUTO;
        public const ushort DefaultAutoManual_CH2 = VAL_AUTO;
        public const ushort DefaultMultiSvNo_CH1  = VAL_MULTI_SV_0;
        public const ushort DefaultMultiSvNo_CH2  = VAL_MULTI_SV_0;
    }
}

/// <summary>
/// DM420PR 스텝모터 드라이버 Modbus 파라미터 정의
///
/// 검증 환경(원본): Stepperonline DM420PR, 소프트웨어 V1.2.7 커맨드 로그 기반, 19200bps
/// 통신 설정(현재): RS485, 9600 bps, 8-N-1, Slave 1번
///   TM2-22CB와 RS485 버스를 공유하기 위해 원래 검증된 19200bps에서 9600bps로
///   변경. 드라이버 통신속도 설정(DIP 스위치)도 9600bps로 현장 변경 완료 (2026-07-28).
///
/// 원래 별도 파일(DM420PR_Params.cs)로 관리되던 내용을 HW_Set.cs로 통합했습니다.
/// DM420PR.cs 등 기존 코드는 수정 없이 그대로 이 클래스를 참조합니다.
/// </summary>
public static class DM420PR_Params
{
    // ── RS485 기본 통신 설정 ──────────────────────────────────────────────────
    public const int    BaudRate  = 9600;     // TM2-22CB와 버스 공유를 위해 19200 → 9600으로 변경 (현장 설정 완료)
    public const int    DataBits  = 8;
    public const string Parity    = "None";   // System.IO.Ports.Parity.None
    public const int    StopBits  = 1;
    public const byte   SlaveAddr = 1;        // 드라이버 DIP 스위치 설정과 일치해야 함

    // ── 레지스터 주소 ────────────────────────────────────────────────────────
    // Stepperonline 커맨드 로그: [Write]No: P1105 Addr: 0x001d
    public const ushort REG_JOG_SPEED  = 0x001d; // P1105: JOG 속도 (부호 있는 int16, 단위: RPM)
    // Stepperonline 커맨드 로그: [Write]No: P1902 Addr: 0x0027
    public const ushort REG_MOTION_CMD = 0x0027; // P1902: 모션 제어 명령2

    // ── REG_MOTION_CMD 에 쓰는 명령값 ────────────────────────────────────────
    public const ushort CMD_SPEED_MODE = 0x0100; // 속도모드 진입 & 현재 모션 정지
    public const ushort CMD_RUN        = 0x0002; // 속도모드 실행 (CMD_SPEED_MODE + 속도 설정 후 사용)
    public const ushort CMD_STOP       = 0x0000; // 완전 정지 (CMD_SPEED_MODE 이후 사용)

    // ── 속도 범위 ──────────────────────────────────────────────────────────
    public const int MaxRpm =  10000; // 드라이버 최대 허용 속도 (RPM)
    public const int MinRpm =      0;

    // ── 방향 규칙 ──────────────────────────────────────────────────────────
    // REG_JOG_SPEED 에 양수 → CW (시계 방향)
    // REG_JOG_SPEED 에 음수 → CCW (반시계 방향)
    // 음수 전송: (ushort)(short)(-rpm) — 2의 보수로 인코딩
}

// ============================================================================
// 3. 통신 장애 처리 공통 정책 (ARIO Modbus TCP, TM2-22CB/DM420PR RS485 RTU 공통)
// ============================================================================
public static class CommPolicy
{
    public const int RetryCount   = 3;   // 응답 실패시 재시도 횟수
    public const int TimeoutSec   = 180; // 재시도 포함 최종 실패로 판단하는 타임아웃 (3분)

    // 타임아웃(단절) 판정 시 동작 (상세 흐름은 sw.md "통신 장애 처리" 참고):
    //   1) 알람 발생 + 팝업 메시지 표시 + m_iLED=2(경고, orange)
    //   2) 작업(레시피) 실행 중이었다면 즉시 일시정지 처리
    //   3) 일시정지 공통 안전동작 수행: 온도 SV 내림(정지) + 펌프 Off
    //   4) DB 알람 로그 기록
}
