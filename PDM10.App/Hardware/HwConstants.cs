namespace PDM10.App.Hardware;

// hw.md 그대로 코드화. ARIO(Modbus TCP) / TM2-22CB, DM420PR(Modbus RTU, RS-485 공유버스) 레지스터 맵.

// 1. ARIO 시리즈 (Autonics Modbus TCP 리모트 I/O)
//    구성: C-MT(TCP 커플러) - Slot1 AI02C2 - Slot2 DI04N - Slot3 DO08N
public static class ARIO
{
    public static class CMT
    {
        public const int DefaultPort = 502;
        public const byte UnitId = 1;
    }

    public static class AI02C2
    {
        // MTO-ARIOCMTU1 매뉴얼 5.2.4/5.3.2 : "302001~302256 (0x07D0~0x08CF)" - Modicon 5자리 표기는
        // 1-based라 실제 와이어 주소는 -1 한 값이다(302001 -> 0x07D0). 이전 값(0x07D1)은 여기서 +1 밀려
        // 있었던 실수 - AI01이 실제로는 AI02 레지스터를, AI02는 DI04N 레지스터를 읽고 있었다.
        public const ushort REG_CH1 = 0x07D0; // Modicon 302001 : Channel 1 측정값 (16bit, R, FC04)
        public const ushort REG_CH2 = 0x07D1; // Modicon 302002 : Channel 2 측정값 (16bit, R, FC04)

        public const double PressureAt4mA_bar = 0.0;
        public const double PressureAt20mA_bar = 10.0;

        // MTO-ARIOCMTU1 매뉴얼 4.2.1 예시("채널1에 10.000V 입력 시 raw ≈ 0x270D = 10,000") 기준 :
        // 이 제조사 아날로그 모듈은 raw = 물리량 x 1000 방식을 쓴다. AI02C2는 전류(mA) 입력이므로
        // 4mA -> raw 4000, 20mA -> raw 20000. (실측 raw가 약 4000 부근으로 나와 이 값과 일치함 확인됨)
        public const double RawAt4mA = 4000;
        public const double RawAt20mA = 20000;
    }

    public static class DI04N
    {
        public const ushort REG = 0x07D2; // Modicon 302003 (16bit, R, FC04) - AI02C2(2채널=2레지스터) 다음 슬롯
        public const ushort MASK_P1 = 0x0100; // Emg
        public const ushort MASK_P2 = 0x0200; // Door
        public const ushort MASK_P3 = 0x0400; // Pump water check
        public const ushort MASK_P4 = 0x0800; // 미사용(예비)
    }

    public static class DO08N
    {
        // 매뉴얼 5.3.2 : "402001~402256 (0x07D0~0x08CF)" - 연결된 출력 모듈이 DO08N 하나뿐이라
        // 출력 영역의 첫 레지스터(402001 = 0x07D0)를 그대로 쓴다.
        public const ushort REG = 0x07D0; // Modicon 402001 (16bit, W, FC06/16)
        public const ushort MASK_P1 = 0x0100; // sol N2
        public const ushort MASK_P2 = 0x0200; // sol H2
        public const ushort MASK_P3 = 0x0400; // sol Cell
        public const ushort MASK_P4 = 0x0800; // sol Vent
        public const ushort MASK_P5 = 0x1000; // Fan
        public const ushort MASK_P6 = 0x2000; // LED R
        public const ushort MASK_P7 = 0x4000; // LED G
        public const ushort MASK_P8 = 0x8000; // LED B
    }
}

// 2. TM2-22CB (Autonics 온도조절기, Modbus RTU) - CH1 온도 제어
public static class TM2_22CB
{
    public const int BaudRate = 9600;
    public const int DataBits = 8;
    public const string Parity = "None";
    public const int StopBits = 1;
    public const byte UnitAddress = 2;

    public const int RepeatIntervalMs = 1000;
    public const int FrameTimeMs = 10;
    public const int ResponseWaitMs = 20;

    public const ushort VAL_RUN = 0;
    public const ushort VAL_STOP = 1;
    public const ushort VAL_AUTO = 0;
    public const ushort VAL_MANUAL = 1;
    public const ushort VAL_MULTI_SV_0 = 0;
    public const ushort VAL_OPERATING_TYPE_HEATING = 0; // CH1 Operating Type : 0=Heating, 1=Cooling, 2=Heating&Cooling

    // 사용자 요청 : 가열측 히스테리시스(REG_HEATING_ON_HYSTERESIS)를 0.5도로 낮추고 싶다는 요청 -
    // 이 값의 소수점 자리는 CH1 Input Type(H/L)에 종속된다(사용자 매뉴얼 MCT-TMU1 6.1.1절) : K(CA).H
    // (정수, 현재 출하 설정)에서는 1~100(정수)만 가능해 최솟값이 1이고, K(CA).L(소수점 1자리)에서는
    // 0.1~100.0까지 가능하다. K(CA).L의 코드값 1은 실기로 확인됨(전환 후 REG_INPUT_TYPE 읽으면 1) -
    // 전환 시 장치가 Hysteresis 등 기존 값을 새 스케일로 자동 환산해준다(예: raw 2(H, 2도) ->
    // raw 20(L, 2.0도), 값 자체는 유지됨 - SV/SV Low·High Limit만 매뉴얼 6.1.2절 Note대로 초기화됨).
    // 사용자가 DAQMaster로 Input Type을 직접 한 번 바꾸고, Hysteresis는 raw 5(=0.5도)로 한 번
    // 직접 써서(스크립트로 적용, 실기 확인 완료) 맞췄다(둘 다 한 번 설정하면 바뀌지 않는 값이라 앱이
    // 매번 재확인/재적용할 필요는 없다는 사용자 판단) - Tm22cbClient는 연결 시 이 레지스터의 실제
    // 현재값만 읽어(RefreshScale) 그에 맞는 스케일(×10/÷10)로 SV/PV를 해석한다. 이 읽기 자체는
    // 쓰기가 아니라 매번 해도 부담이 없고, SV 쓰기(SetTemp)가 실제 장치 모드와 다른 스케일로 나가
    // 10배 온도가 잘못 들어가는 걸 막아주므로 유지한다.
    public const ushort VAL_INPUT_TYPE_K_CA_L = 1;

    // 레지스터 주소 출처 : ref/MWA-TMC1-V2.2-KO_W.pdf(통신 매뉴얼) 3.4절, TM2 컬럼 기준.
    // 사용자 요청 : CH1의 모든 파라미터를 진단용으로 한 번에 읽기 위해 문서에 나온 CH1 레지스터를
    // 그룹별로 빠짐없이 정리했다(괄호 안은 각 파라미터의 출하사양).
    public static class CH1
    {
        // 3.4.1 모니터링/수동 제어 설정 그룹 (0x0000~)
        public const ushort REG_SV = 0x0000;          // 400001 : 설정값(SV)
        public const ushort REG_HEATING_MV = 0x0001;  // 400002 : 가열측 조작량(%)
        public const ushort REG_COOLING_MV = 0x0002;  // 400003 : 냉각측 조작량(%)
        public const ushort REG_AUTO_MANUAL = 0x0003; // 400004 : 자동/수동 제어 (0=AUTO, 1=MANUAL, 출하값 0)

        // 3.4.2 제어 동작 그룹 Part 1 (0x0064~)
        public const ushort REG_RUN_STOP = 0x0064;    // 400101 : 제어 출력 운전/정지 (0=RUN, 1=STOP, 출하값 0)
        public const ushort REG_MULTI_SV_NO = 0x0065; // 400102 : 멀티 SV No 선택 (출하값 0)
        public const ushort REG_SV0 = 0x0066;         // 400103 : SV-0 설정값
        public const ushort REG_SV1 = 0x0067;         // 400104 : SV-1 설정값
        public const ushort REG_SV2 = 0x0068;         // 400105 : SV-2 설정값
        public const ushort REG_SV3 = 0x0069;         // 400106 : SV-3 설정값

        // 3.4.2 제어 동작 그룹 Part 2 (0x00C8~)
        public const ushort REG_AUTO_TUNING_EXECUTE = 0x00C8;        // 400201 : 오토튜닝 실행/정지 (0=OFF,1=ON, 출하값 0)
        public const ushort REG_HEATING_PROPORTIONAL_BAND = 0x00C9;  // 400202 : 가열측 비례대 폭 (출하값 10.0℃)
        public const ushort REG_COOLING_PROPORTIONAL_BAND = 0x00CA;  // 400203 : 냉각측 비례대 폭 (출하값 10.0℃)
        public const ushort REG_HEATING_INTEGRAL_TIME = 0x00CB;      // 400204 : 가열측 적분 시간 (출하값 0초)
        public const ushort REG_COOLING_INTEGRAL_TIME = 0x00CC;      // 400205 : 냉각측 적분 시간 (출하값 0초)
        public const ushort REG_HEATING_DERIVATION_TIME = 0x00CD;    // 400206 : 가열측 미분 시간 (출하값 0초)
        public const ushort REG_COOLING_DERIVATION_TIME = 0x00CE;    // 400207 : 냉각측 미분 시간 (출하값 0초)
        public const ushort REG_DEAD_OVERLAP_BAND = 0x00CF;          // 400208 : 가열/냉각 데드/오버랩 밴드 (출하값 0)
        public const ushort REG_MANUAL_RESET = 0x00D0;               // 400209 : 비례 제어 시 수동 리셋 (출하값 50.0%)
        public const ushort REG_HEATING_ON_HYSTERESIS = 0x00D1;      // 400210 : 가열측 히스테리시스 (출하값 2)
        public const ushort REG_HEATING_OFF_OFFSET = 0x00D2;         // 400211 : 가열측 OFF시 오프셋 (출하값 0)
        public const ushort REG_COOLING_ON_HYSTERESIS = 0x00D3;      // 400212 : 냉각측 히스테리시스 (출하값 2)
        public const ushort REG_COOLING_OFF_OFFSET = 0x00D4;         // 400213 : 냉각측 OFF시 오프셋 (출하값 0)
        public const ushort REG_MV_LOW_LIMIT = 0x00D5;                // 400214 : 조작량(MV) 하한값 (출하값 0.0%)
        public const ushort REG_MV_HIGH_LIMIT = 0x00D6;               // 400215 : 조작량(MV) 상한값 (출하값 100.0%)
        public const ushort REG_RAMP_UP_RATE = 0x00D7;                // 400216 : 램프 상승 변화율 (출하값 0=OFF)
        public const ushort REG_RAMP_DOWN_RATE = 0x00D8;              // 400217 : 램프 하강 변화율 (출하값 0=OFF)
        public const ushort REG_RAMP_TIME_UNIT = 0x00D9;              // 400218 : 램프 시간 단위 (0=초,1=분,2=시간, 출하값 1)

        // 3.4.3 초기 설정 그룹 (0x012C~)
        public const ushort REG_INPUT_TYPE = 0x012C;          // 400301 : 입력 사양 (출하값 0=K(CA).H)
        public const ushort REG_UNIT = 0x012D;                // 400302 : 센서 온도 단위 (0=℃,1=℉, 출하값 0)
        public const ushort REG_INPUT_BIAS = 0x012E;          // 400303 : 입력 보정 (출하값 0)
        public const ushort REG_DIGITAL_FILTER = 0x012F;      // 400304 : 입력 디지털 필터 (출하값 0.1초)
        public const ushort REG_SV_LOW_LIMIT = 0x0130;        // 400305 : SV 하한값 (출하값 -200)
        public const ushort REG_SV_HIGH_LIMIT = 0x0131;       // 400306 : SV 상한값 (출하값 1350)
        public const ushort REG_OPERATING_TYPE = 0x0132;      // 400307 : 제어 출력 동작 모드(0=Heating,1=Cooling,2=Heating&Cooling, 출하값 0)
        public const ushort REG_CONTROL_METHOD = 0x0133;      // 400308 : 온도 제어 방식 (0=PID, 1=ONOFF, 출하값 0)
        public const ushort REG_AUTO_TUNING_MODE = 0x0134;    // 400309 : 오토튜닝 모드 (0=TUN1,1=TUN2, 출하값 0)
        public const ushort REG_HEATING_CONTROL_TIME = 0x0135; // 400310 : 가열측 제어 주기 (출하값 20.0초, Relay)
        public const ushort REG_COOLING_CONTROL_TIME = 0x0136; // 400311 : 냉각측 제어 주기 (출하값 20.0초, Relay)
        public const ushort REG_OUTPUT_TYPE = 0x0137;          // 400312 : 제어 출력 형태 (0=SSR,1=CURRENT, 출하값 1)
        public const ushort REG_CURRENT_OUTPUT_RANGE = 0x0138; // 400313 : 전류 출력 범위 (0=4-20mA,1=0-20mA, 출하값 0)

        // 3.4.4 제어 설정 그룹 (0x0190~)
        public const ushort REG_MULTI_SV_COUNT = 0x0190;   // 400401 : 멀티 SV 개수 (0=1EA,1=2EA,2=4EA, 출하값 0)
        public const ushort REG_INITIAL_MANUAL_MV = 0x0191; // 400402 : 수동 제어 시 초기 조작량 모드 (0=AUTO-MV,1=PRESET-MV, 출하값 0)
        public const ushort REG_PRESET_MANUAL_MV = 0x0192; // 400403 : 수동 제어 시 초기 조작량 (출하값 0.0%)
        public const ushort REG_SENSOR_ERROR_MV = 0x0193;  // 400404 : 센서 에러 발생 시 조작량 (출하값 0.0%)
        public const ushort REG_STOP_MV = 0x0194;          // 400405 : 제어 정지 시 조작량 - ON/OFF 제어 0.0(OFF)/100.0(ON)(출하값 0.0)
        public const ushort REG_STOP_ALARM_OUT = 0x0195;   // 400406 : 제어 정지 시 경보 출력 (0=CONTINUE,1=OFF, 출하값 0)

        public const ushort REG_PV = 0x03E8; // 301001 (FC04, Input Register) : 현재 측정값(PV)
    }

    // 사용자 요청 : 온도 설정값(SV)처럼 통신 국번도 장치에서 직접 읽어와 보여준다 - 코드에 가정해둔
    // UnitAddress(2)가 실제 장치 설정과 일치하는지 확인용. 301026(FC04, Input Register), 01~31, 채널별이
    // 아닌 장치 전체 값이라 CH1 밖에 둔다.
    public const ushort REG_UNIT_ADDRESS = 0x0401;

    // 사용자 요청("어드레스 다른 값들도") : 3.3절, 장치 자기 식별/주소 정보 블록(FC04, Input Register).
    // 300101(0x0064)~300126(0x007D), 26개 레지스터가 연속이라 한 번에 읽는다. 채널별이 아닌 장치
    // 전체 값이라 CH1 밖에 둔다. 모델명 1~4(TM2는 "TM2-22CB" 8글자, 2바이트/레지스터 ASCII)만 실제
    // 값이 있고 5~10은 TM2에서는 비어있다(매뉴얼 출하사양 열 참고).
    public const ushort REG_PRODUCT_NO_H = 0x0064;   // 300101 : 제품 번호 H
    public const ushort REG_PRODUCT_NO_L = 0x0065;   // 300102 : 제품 번호 L
    public const ushort REG_HW_VERSION = 0x0066;     // 300103 : 하드웨어 버전
    public const ushort REG_SW_VERSION = 0x0067;     // 300104 : 소프트웨어 버전
    public const ushort REG_MODEL_NAME_1 = 0x0068;   // 300105 : 모델명 1(ASCII 2글자) - 이 주소부터 10개 레지스터 연속(모델명 1~10)
    public const ushort REG_COIL_STATUS_START = 0x0075;   // 300118
    public const ushort REG_COIL_STATUS_QTY = 0x0076;     // 300119
    public const ushort REG_INPUT_STATUS_START = 0x0077;  // 300120
    public const ushort REG_INPUT_STATUS_QTY = 0x0078;    // 300121
    public const ushort REG_HOLDING_REG_START = 0x0079;   // 300122
    public const ushort REG_HOLDING_REG_QTY = 0x007A;     // 300123
    public const ushort REG_INPUT_REG_START = 0x007B;     // 300124
    public const ushort REG_INPUT_REG_QTY = 0x007C;       // 300125
    public const ushort REG_CHANNEL_QTY = 0x007D;         // 300126

    // 3.4.7 통신 설정 그룹(0x025C, 400605) : 통신쓰기 허가/금지 - 0=ENABLE, 1=DISABLE(출하값 0).
    // DISABLE이면 이 클래스의 모든 쓰기(SetTemp/Run/Stop 포함)가 장치에서 조용히 무시된다.
    public const ushort REG_COMM_WRITE = 0x025C;

    // Function 02(Read Discrete Inputs) 주소 공간 - Holding/Input Register 주소 공간과 별개(같은 0x0000이라도
    // 다른 뜻). 3.2절, 100001(0x0000) : CH1 LED(OUT) - 제어 출력(히터/SSR)이 지금 실제로 ON인지 여부.
    // CH1 RUN/STOP 상태 표시용이다. 냉각 Fan(DO05) 제어에는 사용하지 않는다.
    public static class Status
    {
        public const ushort REG_CH1_OUTPUT_ON = 0x0000; // 100001
    }

    public const double DefaultSV_CH1 = 20.0;
    public const ushort DefaultRunStop_CH1 = VAL_RUN;
    public const ushort DefaultAutoManual_CH1 = VAL_AUTO;
}

// DM420PR 스텝모터 드라이버 (Modbus RTU, TM2-22CB와 RS485 버스 공유)
public static class DM420PR_Params
{
    public const int BaudRate = 9600;
    public const int DataBits = 8;
    public const string Parity = "None";
    public const int StopBits = 1;
    public const byte SlaveAddr = 1;

    public const ushort REG_JOG_SPEED = 0x001d;  // P1105 : JOG 속도 (부호있는 int16, RPM)
    public const ushort REG_MOTION_CMD = 0x0027; // P1902 : 모션 제어 명령2

    public const ushort CMD_SPEED_MODE = 0x0100;
    public const ushort CMD_RUN = 0x0002;
    public const ushort CMD_STOP = 0x0000;

    public const int MaxRpm = 10000;
    public const int MinRpm = 0;
    // REG_JOG_SPEED 양수=CW, 음수=CCW (2의 보수 인코딩)
}

// 3. 통신 장애 처리 공통 정책 (ARIO/TM2-22CB/DM420PR 공통)
public static class CommPolicy
{
    public const int RetryCount = 3;
    public const int TimeoutSec = 180;
}
