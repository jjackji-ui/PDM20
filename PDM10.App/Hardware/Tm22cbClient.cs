namespace PDM10.App.Hardware;

// TM2-22CB 온도조절기. CH1만 사용하며 CH2는 예비 채널이다.
public class Tm22cbClient(Rs485Bus bus)
{
    // 사용자 요청(히스테리시스 0.5도) : CH1 Input Type이 K(CA).L(소수점 1자리, HwConstants.
    // VAL_INPUT_TYPE_K_CA_L 참고)로 바뀌면 PV/SV 레지스터도 raw=실제값×10 스케일이 된다. 이 전환은
    // DAQMaster로 사용자가 직접 하므로, 여기서는 연결 시(RefreshScale) 실제 현재 설정을 읽어 캐시해둔
    // 뒤 그에 맞는 스케일만 적용한다 - 미리 단정해서 ×10으로 쓰면 아직 전환 전인 장치에 실제 의도의
    // 10배 온도가 들어가는 위험한 상황이 생긴다.
    private bool _decimalModeCh1;

    public void RefreshScale()
    {
        _decimalModeCh1 = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_INPUT_TYPE, 1)[0]
            == TM2_22CB.VAL_INPUT_TYPE_K_CA_L;

    }

    public double ReadPresentTemp()
    {
        var raw = bus.ReadInputRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_PV, 1)[0];
        return _decimalModeCh1 ? raw / 10.0 : raw;
    }

    // 사용자 요청 : 온도 설정값(SV)처럼 통신 국번도 장치에서 직접 읽어와 보여준다. 주의 : 이 요청 자체를
    // 우리가 가정한 UnitAddress(2)로 보내야 응답이 오므로, 가정이 틀렸다면 "다른 값"이 아니라 응답 없음
    // (타임아웃)으로 나타난다 - 응답이 왔다면 그 값이 실제 설정과 일치함을 재확인하는 용도.
    public ushort ReadUnitAddress() =>
        bus.ReadInputRegisters(TM2_22CB.UnitAddress, TM2_22CB.REG_UNIT_ADDRESS, 1)[0];

    // 사용자 보고("DT 키패드로 SV 바꿔도 반영 안 됨, 실제 TM2 읽어보니 이전 값 그대로") 조사 : 이 메서드가
    // REG_MULTI_SV_NO -> REG_SV0 -> REG_SV 순서로 레지스터 3개를 따로따로 쓰고 있었는데, 각 쓰기가 개별
    // try/catch 없이 순서대로 실행되다 보니 앞의 두 쓰기(MULTI_SV_NO/SV0) 중 하나라도 RS-485 순간 오류로
    // 예외가 나면 정작 실제로 읽고 쓰는 REG_SV(TryReadCurrentSv가 확인하는 바로 그 레지스터) 쓰기까지
    // 통째로 건너뛰어졌다 - Main 레시피는 도달까지 10초마다 계속 재시도해서 언젠가 다 성공하는 순간이
    // 걸려 결국 반영됐지만, DT 키패드는 3회(약 2.4초)만 시도하고 끝나 이 실패가 그대로 노출됐다.
    // MULTI_SV_NO/SV0를 추가로 맞추던 이유(다단 SV 프리셋 드리프트)는 이전에 실제 레지스터를 직접
    // 읽어 Multi SV 개수가 이미 1EA(0)임을 확인해 disproven 처리했다 - 불필요한 쓰기를 없애 REG_SV
    // 직접 쓰기만 남긴다(직접 스크립트로 검증했던 것과 동일한, 실제로 안정적으로 반영되는 방식).
    // 사용자 요청(SV는 계속 정수로 입력/표시) : Input Type이 K(CA).L로 바뀌어도 SV는 항상 정수(1도
    // 단위)로 반올림해서 쓴다 - 정수로 반올림한 뒤에만 스케일(×10)을 적용한다.
    public void SetTemp(double tempC)
    {
        double clamped = Math.Clamp(tempC, 30, 80);
        double rounded = Math.Round(clamped);
        ushort sv = (ushort)(_decimalModeCh1 ? rounded * 10 : rounded);
        bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_SV, sv);
    }

    // 사용자 요청 : SetTemp가 실제로 장치에 반영됐는지 확인(재시도 판단용)하기 위해 현재 SV를 다시 읽는다.
    public int ReadCurrentSv()
    {
        var raw = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_SV, 1)[0];
        return _decimalModeCh1 ? raw / 10 : raw;
    }

    // 사용자 요청 : 오토튜닝 중 실시간 진단 표시(가열측 조작량 %)에 쓴다.
    public int ReadHeatingMv() =>
        bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_MV, 1)[0];

    public void Run() => bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_RUN_STOP, TM2_22CB.VAL_RUN);
    public void Stop() => bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_RUN_STOP, TM2_22CB.VAL_STOP);

    // 사용자 보고 : "SV는 잘 들어갔는데 동작(RUN) ON이 안 됨" - Run/Stop 쓰기(REG_RUN_STOP)도 SetTemp와
    // 같은 RS-485 단발성 쓰기라 유실될 수 있다. SetTemp처럼 실제로 반영됐는지 재시도 판단용으로 다시 읽는다.
    public int ReadRunStop() =>
        bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_RUN_STOP, 1)[0];

    // 진짜 원인(DAQMaster로 확인) : CH1 Control Method=PID, 적분/미분=0초(순수 비례 제어)에서 Manual
    // Reset이 출하값 50%라 PV=SV에서도 출력이 0%가 안 되던 문제 - Manual Reset=0으로 강제해 해결.
    // Operating Type/Stop MV도 항상 안전값(Heating/0.0)으로 강제한다. Heating_OFF Offset은 Control
    // Method가 PID인 이 장치에서 아예 미사용(DAQMaster에 "---"로 표시됨)이라 쓰기 대상에서 뺐다
    // (사용자 요청 : 불필요한 루틴 제거).
    // 사용자 보고로 실기 확인(직접 레지스터 읽기) : Multi SV 개수는 이미 1EA(0)였고, SV0/SV에 값을 쓰면
    // 몇 초 뒤에도 그대로 유지됐다 - 멀티 SV 프리셋 문제가 아니었음을 확인해 관련 강제 쓰기는 제거한다
    // (원인은 RS-485 단발성 쓰기 유실 쪽 - OnToggleTempRun/ApplySafetyStop의 재전송으로 대응).
    public void EnsureSafeOutputConfig()
    {
        bus.ExecuteTransaction(() =>
        {
            bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_OPERATING_TYPE, TM2_22CB.VAL_OPERATING_TYPE_HEATING);
            bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_STOP_MV, 0);
            bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_MANUAL_RESET, 0);
        });
    }


    // 사용자 요청 : 구간별 PID 자동전환 - HardwareCommunicationService가 목표온도에 맞는 구간의
    // 비례대/적분시간/미분시간을 여기로 써서 CH1의(SV0~SV3과 무관하게 1세트뿐인) PID를 미리 맞춘다.
    // 값은 장치 원시(raw) 레지스터값 그대로 왕복 기록/재생만 한다(ReadPresentTemp의 기존 TODO 주석과
    // 같은 이유 - Dot 스케일을 임의로 해석하지 않음).
    public void WriteHeatingPid(ushort proportionalBandRaw, ushort integralTimeSec, ushort derivationTimeSec)
    {
        bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_PROPORTIONAL_BAND, proportionalBandRaw);
        bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_INTEGRAL_TIME, integralTimeSec);
        bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_DERIVATION_TIME, derivationTimeSec);
    }

    // 오토튜닝 완료 후 장치가 계산한 결과값을 읽어 구간에 저장할 때 쓴다.
    public (ushort ProportionalBandRaw, ushort IntegralTimeSec, ushort DerivationTimeSec) ReadHeatingPid()
    {
        var p = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_PROPORTIONAL_BAND, 1)[0];
        var i = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_INTEGRAL_TIME, 1)[0];
        var d = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_DERIVATION_TIME, 1)[0];
        return (p, i, d);
    }

    public void StartAutoTuning() =>
        bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_AUTO_TUNING_EXECUTE, 1);

    public void StopAutoTuning() =>
        bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_AUTO_TUNING_EXECUTE, 0);

    // 1이 반영된 뒤 다시 0으로 돌아오면 장치가 오토튜닝을 끝낸 것으로 본다(HardwareCommunicationService
    // .RunZoneAutoTuneAsync가 폴링).
    public ushort ReadAutoTuningExecute() =>
        bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_AUTO_TUNING_EXECUTE, 1)[0];

    // 사용자 보고 : "Run/Stop 토글은 ON인데 Fan/히터 출력이 안 켜짐" - RUN 명령(REG_RUN_STOP)은 반영됐는데
    // EnsureSafeOutputConfig의 레지스터 3개 중 하나가 RS-485 순간 오류로 유실되면(예: Operating Type이
    // Heating이 아니거나 Manual Reset이 50%로 남아있으면) RUN 상태여도 실제 출력이 0%로 막힐 수 있다 -
    // SetTemp/TempRun처럼 실제로 반영됐는지 확인(재시도 판단용)한다.
    public bool IsSafeOutputConfigOk()
    {
        var opType = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_OPERATING_TYPE, 1)[0];
        var stopMv = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_STOP_MV, 1)[0];
        var manualReset = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_MANUAL_RESET, 1)[0];
        return opType == TM2_22CB.VAL_OPERATING_TYPE_HEATING && stopMv == 0 && manualReset == 0;
    }

    // 사용자 요청(RS-485 이벤트 기반 재설계) : Poll()이 500ms마다 이 3개 레지스터를 읽어 캐시해두고
    // 목표(항상 Heating/0/0)와 비교한다. IsSafeOutputConfigOk()는 그 비교까지 한 번에 하는 bool을
    // 돌려주지만(RunZoneAutoTuneAsync가 여전히 사용), Poll() 쪽은 3개 실제값을 그대로 캐시해뒀다가
    // HardwareCommunicationService.IsSafeConfigApplied()에서 비교하므로 원시값 자체가 필요하다.
    public (int OperatingType, int StopMv, int ManualReset) ReadSafeOutputConfig()
    {
        var opType = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_OPERATING_TYPE, 1)[0];
        var stopMv = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_STOP_MV, 1)[0];
        var manualReset = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_MANUAL_RESET, 1)[0];
        return (opType, stopMv, manualReset);
    }

    private ushort[]? TryReadHolding(byte addr, ushort start, ushort count)
    {
        try { return bus.ReadHoldingRegisters(addr, start, count); }
        catch { return null; }
    }

    private ushort[]? TryReadInput(byte addr, ushort start, ushort count)
    {
        try { return bus.ReadInputRegisters(addr, start, count); }
        catch { return null; }
    }

    // 사용자 요청 : "TM1(CH1)의 모든 파라미터 값을 읽어달라" - 통신 매뉴얼(ref/MWA-TMC1-V2.2-KO_W.pdf)에
    // 나온 CH1 레지스터를 그룹별로(주소가 연속인 구간끼리 한 번에) 전부 읽어 사람이 읽을 수 있는 보고서
    // 문자열로 만든다. 값은 장치가 돌려준 원시(raw) 정수 그대로 표시한다 - 파라미터마다 소수점 자리수
    // 표시 방식(Dot)이 달라 스케일을 섣불리 되돌리면 오히려 오해를 부를 수 있어, 원시값 + 매뉴얼 상
    // 출하값을 나란히 보여주고 해석은 사람이 하도록 한다.
    // 사용자 보고("계속 읽기 실패") 조사 : 이전 버전은 한 구간이라도 예외가 나면(예: 장치 자기 식별
    // 블록의 "Reserved"로 표시된 레지스터(300115~300117)는 일부 장치 펌웨어에서 응답을 거부할 수 있음)
    // 전체 보고서가 통째로 "읽기 실패"가 됐다. 이제 구간별로 따로 읽어서, 한 구간이 실패해도 나머지는
    // 정상 표시되도록 하고 Reserved 구간(0x0072~0x0074)은 아예 요청하지 않는다.
    public string ReadAllCh1ParametersReport()
    {
        var addr = TM2_22CB.UnitAddress;
        var block1 = TryReadHolding(addr, TM2_22CB.CH1.REG_SV, 4);               // 0x0000~0x0003
        var block2 = TryReadHolding(addr, TM2_22CB.CH1.REG_RUN_STOP, 6);          // 0x0064~0x0069
        var block3 = TryReadHolding(addr, TM2_22CB.CH1.REG_AUTO_TUNING_EXECUTE, 18); // 0x00C8~0x00D9
        var block4 = TryReadHolding(addr, TM2_22CB.CH1.REG_INPUT_TYPE, 13);       // 0x012C~0x0138
        var block5 = TryReadHolding(addr, TM2_22CB.CH1.REG_MULTI_SV_COUNT, 6);    // 0x0190~0x0195
        var pvBlock = TryReadInput(addr, TM2_22CB.CH1.REG_PV, 1);
        var unitAddressBlock = TryReadInput(addr, TM2_22CB.REG_UNIT_ADDRESS, 1);
        var commWriteBlock = TryReadHolding(addr, TM2_22CB.REG_COMM_WRITE, 1);
        // 사용자 요청("어드레스 다른 값들도") : 3.3절 장치 자기 식별/주소 정보. Reserved 구간(0x0072~0x0074)은
        // 건너뛰고 두 구간으로 나눠 읽는다 - 제품번호/버전/모델명(0x0064~0x0071)과 주소 정보(0x0075~0x007D).
        var infoBlock1 = TryReadInput(addr, TM2_22CB.REG_PRODUCT_NO_H, 14);  // 0x0064~0x0071
        var infoBlock2 = TryReadInput(addr, TM2_22CB.REG_COIL_STATUS_START, 9); // 0x0075~0x007D

        string V(ushort[]? block, int idx) => block != null ? block[idx].ToString() : "읽기 실패";

        var lines = new List<string>
        {
            $"[장치 정보] 통신 국번(실제값) = {V(unitAddressBlock, 0)}",
            $"[장치 정보] 통신쓰기(ENABLE/DISABLE) = {(commWriteBlock != null ? (commWriteBlock[0] == 0 ? "ENABLE" : "DISABLE - 이 상태면 아래 모든 쓰기가 장치에서 무시됨") : "읽기 실패")}",
            // 사용자 요청 : 하드웨어 모델명은 화면에 표시하지 않는다(장치에서 읽어온 모델명 문자열 - "TM2-22CB" 등 - 표시 줄 제거).
            $"[장치 정보] 제품 번호 H/L = {V(infoBlock1, 0)} / {V(infoBlock1, 1)}",
            $"[장치 정보] 하드웨어 버전 = {V(infoBlock1, 2)}",
            $"[장치 정보] 소프트웨어 버전 = {V(infoBlock1, 3)}",
            $"[장치 정보] Coil status Start/Qty = {V(infoBlock2, 0)} / {V(infoBlock2, 1)}",
            $"[장치 정보] Input status Start/Qty = {V(infoBlock2, 2)} / {V(infoBlock2, 3)}",
            $"[장치 정보] Holding Register Start/Qty = {V(infoBlock2, 4)} / {V(infoBlock2, 5)}",
            $"[장치 정보] Input Register Start/Qty = {V(infoBlock2, 6)} / {V(infoBlock2, 7)}",
            $"[장치 정보] Channel Quantity = {V(infoBlock2, 8)}",
            $"PV(현재값) = {V(pvBlock, 0)}",
            $"SV(설정값) = {V(block1, 0)}",
            $"Heating_MV(가열측 조작량,%) = {V(block1, 1)}",
            $"Cooling_MV(냉각측 조작량,%) = {V(block1, 2)}",
            $"Auto/Manual(0=AUTO,1=MANUAL) = {V(block1, 3)} (출하값 0)",
            $"RUN/STOP(0=RUN,1=STOP) = {V(block2, 0)} (출하값 0)",
            $"Multi SV No = {V(block2, 1)} (출하값 0)",
            $"SV-0 = {V(block2, 2)}",
            $"SV-1 = {V(block2, 3)}",
            $"SV-2 = {V(block2, 4)}",
            $"SV-3 = {V(block2, 5)}",
            $"Auto-Tuning Execute(0=OFF,1=ON) = {V(block3, 0)} (출하값 0)",
            $"Heating_Proportional Band = {V(block3, 1)} (출하값 10.0℃)",
            $"Cooling_Proportional Band = {V(block3, 2)} (출하값 10.0℃)",
            $"Heating_Integral Time = {V(block3, 3)} (출하값 0초)",
            $"Cooling_Integral Time = {V(block3, 4)} (출하값 0초)",
            $"Heating_Derivation Time = {V(block3, 5)} (출하값 0초)",
            $"Cooling_Derivation Time = {V(block3, 6)} (출하값 0초)",
            $"Dead_Overlap Band = {V(block3, 7)} (출하값 0)",
            $"Manual Reset = {V(block3, 8)} (출하값 50.0%)",
            $"Heating_ON Hysteresis = {V(block3, 9)} (출하값 2)",
            $"Heating_OFF Offset = {V(block3, 10)} (출하값 0)",
            $"Cooling_ON Hysteresis = {V(block3, 11)} (출하값 2)",
            $"Cooling_OFF Offset = {V(block3, 12)} (출하값 0)",
            $"MV Low Limit = {V(block3, 13)} (출하값 0.0%)",
            $"MV High Limit = {V(block3, 14)} (출하값 100.0%)",
            $"Ramp_Up Rate = {V(block3, 15)} (출하값 0=OFF)",
            $"Ramp_Down Rate = {V(block3, 16)} (출하값 0=OFF)",
            $"Ramp Time Unit(0=초,1=분,2=시간) = {V(block3, 17)} (출하값 1)",
            $"Input Type = {V(block4, 0)} (출하값 0=K(CA).H)",
            $"Unit(0=℃,1=℉) = {V(block4, 1)} (출하값 0)",
            $"Input Bias = {V(block4, 2)} (출하값 0)",
            $"Digital Filter = {V(block4, 3)} (출하값 0.1초)",
            $"SV Low Limit = {V(block4, 4)} (출하값 -200)",
            $"SV High Limit = {V(block4, 5)} (출하값 1350)",
            $"Operating Type(0=Heating,1=Cooling,2=Heating&Cooling) = {V(block4, 6)} (출하값 0)",
            $"Control Method(0=PID,1=ONOFF) = {V(block4, 7)} (출하값 0)",
            $"Auto-Tuning Mode(0=TUN1,1=TUN2) = {V(block4, 8)} (출하값 0)",
            $"Heating_Control Time = {V(block4, 9)} (출하값 20.0초, Relay)",
            $"Cooling_Control Time = {V(block4, 10)} (출하값 20.0초, Relay)",
            // 사용자 요청 : CH1 Output Type(400312, 0x0137) 명시적으로 확인.
            $"Output Type(0=SSR,1=CURRENT) = {V(block4, 11)} (출하값 1)  <-- 400312",
            $"Current Output Range(0=4-20mA,1=0-20mA) = {V(block4, 12)} (출하값 0)",
            $"Multi SV 개수(0=1EA,1=2EA,2=4EA) = {V(block5, 0)} (출하값 0)",
            $"Initial Manual MV(0=AUTO-MV,1=PRESET-MV) = {V(block5, 1)} (출하값 0)",
            $"Preset Manual MV = {V(block5, 2)} (출하값 0.0%)",
            $"Sensor Error MV = {V(block5, 3)} (출하값 0.0%)",
            $"Stop MV = {V(block5, 4)} (출하값 0.0)",
            $"Stop AlarmOut(0=CONTINUE,1=OFF) = {V(block5, 5)} (출하값 0)",
        };
        return string.Join("\n", lines);
    }
}
