using System.Diagnostics;
using System.Windows;
using PDM10.App.Calc;
using PDM10.App.Data;
using PDM10.App.Hardware;
using PDM10.App.IO;
using PDM10.App.Reports;
using PDM10.App.ViewModels;

namespace PDM10.App.Services;

// sw.md "Work Start" 절 실행 엔진. RunSimulatedAsync(가상 데이터)와 RunRealAsync(실제 하드웨어) 두 경로를 제공한다.
public class WorkEngine
{
    private const double PressureOffsetBar = 1.0; // crossover.py 기본값(대기압 보정)
    private const double TempTolerancePercent = 10.0;
    private const double TempToleranceC = 1.0;
    private const double TimeoutMinutes = 60; // sw.md "공정 기본값" : 도달 판정 타임아웃 60분(온도 도달 대기에는 더 이상 적용 안 함 - 사용자 요청)

    // 사용자 요청 : Tank가 비어있는 상태에서 N2/H2 밸브를 열었을 때 목표 압력에 도달하는 시간을, DT 화면에서
    // 100ms 펄스로 실측한 데이터를 2차식으로 피팅한 캘리브레이션 곡선으로 미리 예측한다 - 압력 센서를
    // 실시간으로 지켜보며 목표에 도달하면 잠그는 방식 대신, 예측한 시간만큼 열었다가 그대로 잠근다.
    // P(x) = a*x^2 + b*x + c (x = 100ms 단위 횟수)를 P에 대해 풀어 x를 구하고 초 단위로 환산한다.
    // 버그 수정 : 이 곡선은 Tank가 0bar(빈 상태)에서 시작한다고 가정한다 - N2 퍼지는 항상 완전 배기 직후라
    // 문제 없었지만, H2는 recipe block마다 실행되는데 Tank가 이전 block이 채워둔 압력을 그대로 이어받은
    // 채로 시작해 목표(target)를 절대압력 그대로 넣으면 실제 필요한 시간보다 훨씬 길게 나와 최대치까지
    // 계속 열려있었다("max로 들어감"). 목표에서 현재 남아있는 압력을 뺀 "남은 만큼"을 곡선에 넣는다.
    // 버그 수정 : 2차식(a<0, 위로 볼록)은 정점(vertex) 이전(상승 구간)과 이후(하강 구간)에 같은 압력을
    // 지나는 두 지점(x)이 있다 - "-" 근은 정점을 지나 압력이 "다시 내려오는" 쪽(더 큰 x, 실제로는 밸브를
    // 계속 열어두면 압력이 내려올 리 없으므로 물리적으로 맞지 않음)이고, "+" 근이 처음 그 압력에 도달하는
    // (더 작은, 올바른) 지점이다. 사용자가 준 원본 실측 데이터(100ms 펄스별 압력)로 직접 검산해보니
    // N2도 H2와 마찬가지로 "+" 근이 실측과 일치했다(예: N2 목표 4bar -> 원본 데이터는 41번째 펄스=4.1초,
    // "+" 근 계산값 41.6, "-" 근 계산값 117.9로 완전히 틀림) - 두 곡선 모두 "+" 근을 쓴다.
    private static double PredictValveOpenSeconds(double targetPressureBar, double currentPressureBar, double a, double b, double c)
    {
        double remaining = targetPressureBar - currentPressureBar;
        if (remaining <= 0) return 0.0; // 이미 목표 이상이면 더 열 필요 없음
        double discriminant = b * b - 4 * a * (c - remaining);
        if (discriminant < 0) return 0.0; // 이 곡선으로는 도달할 수 없는 압력
        double x = (-b + Math.Sqrt(discriminant)) / (2 * a);
        return x * 0.1;
    }

    // 사용자 요청 : DT 화면 수동 N2/H2 밸브 조작에도 같은 예측식을 쓴다(AppState에서 호출) - public static로 공유.
    public static double PredictN2ValveOpenSeconds(double targetPressureBar, double currentPressureBar) =>
        PredictValveOpenSeconds(targetPressureBar, currentPressureBar, -0.00084, 0.13397, -0.11976);

    public static double PredictH2ValveOpenSeconds(double targetPressureBar, double currentPressureBar) =>
        PredictValveOpenSeconds(targetPressureBar, currentPressureBar, -0.0162, 0.8871, -0.3211);

    // 사용자 요청 : 밸브를 연 뒤 압력을 100ms 간격으로 직접 확인하다가 목표에 도달하면 닫는다. 15초
    // 안에 도달하지 못하면 가스 밸브를 확인하라는 메시지(영어)를 띄운다.
    // 버그 수정 : 열림 신호를 다시 보내기만 하는 재시도는(밸브가 이미 열려있는 상태라 신호 자체에
    // 변화가 없어) 효과가 없었다(사용자 보고 : N2 목표 2bar에서 0.4bar까지만 차고 더 진행되지 않음).
    // 밸브를 실제로 한 번 닫아 상태를 확실히 바꾼 뒤 1초 기다려 압력 센서가 안정화된 값을 읽고, 그래도
    // 목표에 못 미치면 남은 만큼을 다시 채우도록 밸브를 연다. 이 재시도는 최대 3회까지만 하고, 3회를
    // 다 써도 도달하지 못하면 메시지 없이 그대로 다음 단계로 진행한다(무한 알람 반복 방지).
    private async Task WaitForPressureOrPredictedTimeoutAsync(string expId, Func<double> readCurrent, double target, bool isN2, string label, CancellationToken ct)
    {
        var hw = HardwareCommunicationService.Instance;
        var state = AppState.Instance;
        const double TimeoutSec = 15.0;
        const int MaxAttempts = 3;
        void SetValve(bool on) { if (isN2) state.N2On = on; else state.H2On = on; }

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var sw = Stopwatch.StartNew();
            while (readCurrent() < target && sw.Elapsed.TotalSeconds < TimeoutSec)
            {
                ct.ThrowIfCancellationRequested();
                CheckSafetyConditions(expId, ct);
                await Task.Delay(100, ct);
                hw.RefreshPressuresNow();
            }

            if (readCurrent() >= target) return;
            if (attempt >= MaxAttempts) break;

            SetValve(false);
            // 사용자 요청 : 밸브를 닫은 뒤 압력 확인은 2초 안정화 후에 한다.
            await Task.Delay(2000, ct);
            hw.RefreshPressuresNow();
            if (readCurrent() >= target) return;

            state.StatusText = $"[WARNING] {label}: target {target:0.0}bar not reached within {TimeoutSec:0}s (current {readCurrent():0.0}bar). Check the gas valve. Retrying ({attempt}/{MaxAttempts})...";
            SetValve(true);
            // 사용자 요청 : 밸브를 다시 연 직후에는 압력센서 값이 아직 안정화되지 않았을 수 있으므로
            // 2초 기다린 뒤에 값을 읽어 재시도한다(다음 attempt의 15초 타임아웃에는 포함되지 않는다).
            await Task.Delay(2000, ct);
            hw.RefreshPressuresNow();
        }
        // 3회 재시도 후에도 도달하지 못하면 메시지 없이 종료(사용자 요청) - 호출부가 이어서 밸브를 닫는다.
    }

    public async Task RunSimulatedAsync(RecipeData recipe, CancellationToken ct)
    {
        var state = AppState.Instance;
        var info = InfoFile.Load(FilePaths.InfoPcsPath);
        string rawFileName = FilePaths.GenerateRawFileName(recipe.Name, simulate: true, ExperimentRepository.RawFileExists);
        string expId = info.SerialNo + rawFileName;
        double areaM2 = MembraneGeometry.AreaM2(recipe.DiameterMm);

        var expRecord = new ExperimentRecord
        {
            ExpId = expId,
            MembraneName = recipe.Name,
            SerialNo = info.SerialNo,
            OrgName = info.OrgName,
            Contact = info.Contact,
            Email = info.Email,
            Operator = info.Operator,
            ThicknessUm = recipe.ThicknessUm,
            AreaM2 = areaM2,
            IntervalS = recipe.IntervalSec,
            MaterialType = recipe.MaterialType,
            Manufacturer = recipe.Manufacturer,
            VolumeDm3 = recipe.CellVolumeDm3,
            ExpDate = DateTime.Now.ToString("yyyy-MM-dd"),
            RawFile = rawFileName,
            RecipeName = recipe.Name,
        };
        ExperimentRepository.Insert(expRecord);

        var allResults = new List<ResultRow>();
        var allRaw = new List<RawLogRow>();
        var blockSeries = new List<BlockSeries>();
        var blockErrors = new List<(int BlockNo, int TempC, string Message)>(); // 사용자 요청 : 계산 실패 블록도 계속 진행

        try
        {
        state.StatusText = "[Simulation] Running process.pcs pre-operation...";
        await SimulatePurgeAsync(state, recipe, ct);

        // cht_Main : 레시피 블록을 누적해서 겹쳐 그리므로, 모든 블록이 같은 축(최댓값 기준)을 공유하도록
        // 작업 시작 시 1회만 축을 잡는다(블록마다 다시 잡으면 이전 곡선이 틀어져 보인다).
        // 사용자 요청 : 레시피 블록들 중 가장 높은 압력이 차트 세로축 맨 위에서 30px 아래 지점에
        // 그려지도록 축의 최댓값을 잡는다(예전엔 ×1.1 비율 여백). y = PlotHeight*(1 - value/axisMax)가
        // 30이 되려면 axisMax = value * PlotHeight/(PlotHeight-30).
        double globalMaxPressure = recipe.Blocks.Max(b => b.Pressure) * AppState.PlotHeight / (AppState.PlotHeight - 30.0);
        double globalMaxTime = recipe.Blocks.Max(b => EstimateDecayDurationSec(b.Pressure, recipe.IntervalSec, b.Temperature, b.IsWet, state.PressureToleranceBar));
        state.ResetChartForRecipe(globalMaxPressure, globalMaxTime);

        for (int i = 0; i < recipe.Blocks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var block = recipe.Blocks[i];
            int blockNo = i + 1;
            state.SetActiveBlock(i);

            MeasurementRepository.InsertRecipeBlock(expId, blockNo, block.Temperature, block.Pressure, block.IsWet);

            // 사용자 요청 : 가스를 먼저 채운 뒤 온도를 맞춘다(실제 하드웨어 경로 RunRealAsync와 동일한 순서).
            state.StatusText = $"[Simulation] Recipe {blockNo}/{recipe.Blocks.Count} - Cell Pressure rising to {block.Pressure}bar";
            await SimulateRampAsync(state, isTemp: false, target: block.Pressure, ct);

            state.StatusText = $"[Simulation] Recipe {blockNo}/{recipe.Blocks.Count} - Waiting for temperature {block.Temperature}C (tolerance +/-{TempTolerancePercent:0}%)";
            await SimulateRampAsync(state, isTemp: true, target: block.Temperature, ct);

            state.StatusText = "[Simulation] Waiting for thermal equilibrium... (default 10 min, compressed for simulation)";
            await Task.Delay(400, ct);

            state.StatusText = $"[Simulation] Recipe {blockNo}/{recipe.Blocks.Count} - Measuring (m_dCellP -> 0)";
            state.StartChartBlock(blockNo, $"{block.Temperature}°C", block.IsWet, RecipeBlockDisplay.ColorForTemp(block.Temperature));
            // 버그 수정 : Time을 측정이 다 끝난 뒤 이 for문에서 DateTime.Now로 매기면(루프가 순식간에
            // 도니) 한 블록의 모든 행이 "측정이 끝난 시각"으로 전부 동일하게 찍혔다(사용자 보고 : 2번째
            // 블록의 모든 시간이 종료시간으로 표시됨). 블록 시작 시각을 미리 잡아두고 tSeries(경과초)를
            // 더해 각 행의 실제 측정 시각을 계산한다.
            DateTime blockStartTime = DateTime.Now;
            var (tSeries, pSeries) = await SimulateDecayAsync(state, block.Pressure, recipe.IntervalSec, block.Temperature, block.IsWet, state.PressureToleranceBar, ct);

            var blockRaw = new List<RawLogRow>();
            for (int k = 0; k < tSeries.Count; k++)
                blockRaw.Add(new RawLogRow { Index = k, Time = blockStartTime.AddSeconds(tSeries[k]), Temperature = block.Temperature, Pressure = pSeries[k] });
            MeasurementRepository.InsertRawLogBatch(expId, blockNo, blockRaw);
            allRaw.AddRange(blockRaw);
            blockSeries.Add(new BlockSeries(blockNo, block.Temperature, tSeries, pSeries));

            var (lo, hi) = PressureTolerance.WindowAround(block.Pressure, state.PressureToleranceBar);
            // 사용자 요청 : 압력 변화 지점 부족 등으로 이 블록의 crossover 계산이 실패해도 실험 전체를
            // 중단하지 않는다 - 계산값 자리에 오류 사유를 남기고 다음 블록으로 진행한다.
            ResultRow resultRow;
            try
            {
                var result = CrossoverCalculator.Compute(tSeries, pSeries, areaM2, recipe.CellVolumeDm3,
                    recipe.ThicknessUm, block.Temperature, PressureOffsetBar, lo, hi);
                // 사용자 요청 : 측정값(결과)은 소수점 2째자리까지 계산해서 저장한다.
                resultRow = new ResultRow
                {
                    ExpId = expId,
                    BlockNo = blockNo,
                    FluxUmolM2S = Math.Round(result.FluxUmolM2S, 2),
                    PermeanceGpu = Math.Round(result.PermeanceGpu, 2),
                    PermeabilityBarrer = Math.Round(result.PermeabilityBarrer, 2),
                    DpBar = Math.Round(result.DpBar, 2),
                    NPointsWindow = result.NPointsWindow,
                    EosModel = result.EosModel,
                };
                state.SetChartBlockResult(blockNo, result.FluxUmolM2S, result.PermeanceGpu, result.PermeabilityBarrer); // 사용자 요청 : Hst 화면처럼 블록이 끝나면 결과값을 범례 앞에 바로 표시한다.
            }
            catch (Exception ex)
            {
                resultRow = new ResultRow { ExpId = expId, BlockNo = blockNo, ErrorMessage = ex.Message };
                blockErrors.Add((blockNo, block.Temperature, ex.Message));
                state.StatusText = $"[Simulation] Recipe {blockNo}/{recipe.Blocks.Count} - Calculation failed ({ex.Message}), continuing to next block";
            }
            MeasurementRepository.InsertResult(expId, blockNo, resultRow);
            allResults.Add(resultRow);
        }
        state.FinishChartBlocks(); // 마지막 블록도 더 이상 진행 중이 아니므로 과거(40%) 취급
        state.SetActiveBlock(0); // pn_subRcp 선택 표시를 첫 블록으로 되돌림(사용자 요청: 완료 후 첫 블록이 선택된 상태)

        var xlsxPath = FilePaths.OutputXlsxPath(rawFileName);
        OutputWorkbook.Save(xlsxPath, allResults, allRaw, recipe, info);

        state.StatusText = "[Simulation] Generating PDF report...";
        var pdfPath = FilePaths.OutputPdfPath(rawFileName);
        PdfReportBuilder.Build(pdfPath, expRecord, recipe, allResults, blockSeries, state.PressureToleranceBar);

        info.LastRawFileName = rawFileName;
        info.LastRecipeName = recipe.Name;
        InfoFile.Save(info, FilePaths.InfoPcsPath);

        state.StatusText = $"[Simulation] Measurement completed - {rawFileName}.xlsx / .pdf saved";
        state.ShowWorkCompletePopup(xlsxPath, pdfPath, errorSummary: BuildBlockErrorSummary(blockErrors)); // 사용자 요청 : DT 저장 완료 팝업과 같은 방식으로 표시
        }
        catch (Exception)
        {
            // 사용자 요청("260907b_NR212" 사례) : 예상치 못한 오류로 xlsx/pdf 저장까지 못 가도 DB에 남은
            // 데이터로 복구 저장한다(사용자 중지도 Exception이라 여기서 같이 처리됨).
            TrySaveFromDatabase(expId, expRecord, recipe, rawFileName, info);
            throw;
        }
    }

    // sw.md "Work Start" 실제 하드웨어 경로. process.pcs 예비동작 후 레시피 온도/압력에 도달하면
    // 가스를 채우고 압력감쇠 실측 및 crossover 계산을 진행한다.
    public async Task RunRealAsync(RecipeData recipe, CancellationToken ct)
    {
        var state = AppState.Instance;
        var hw = HardwareCommunicationService.Instance;
        var info = InfoFile.Load(FilePaths.InfoPcsPath);
        string rawFileName = FilePaths.GenerateRawFileName(recipe.Name, simulate: false, ExperimentRepository.RawFileExists);
        string expId = info.SerialNo + rawFileName;
        double areaM2 = MembraneGeometry.AreaM2(recipe.DiameterMm);

        var expRecord = new ExperimentRecord
        {
            ExpId = expId,
            MembraneName = recipe.Name,
            SerialNo = info.SerialNo,
            OrgName = info.OrgName,
            Contact = info.Contact,
            Email = info.Email,
            Operator = info.Operator,
            ThicknessUm = recipe.ThicknessUm,
            AreaM2 = areaM2,
            IntervalS = recipe.IntervalSec,
            MaterialType = recipe.MaterialType,
            Manufacturer = recipe.Manufacturer,
            VolumeDm3 = recipe.CellVolumeDm3,
            ExpDate = DateTime.Now.ToString("yyyy-MM-dd"),
            RawFile = rawFileName,
            RecipeName = recipe.Name,
        };
        ExperimentRepository.Insert(expRecord);

        // 사용자 요청 : recipe block 측정 도중 정지해도 그때까지 모은 데이터는 저장해야 하므로,
        // catch(OperationCanceledException)에서도 접근할 수 있도록 try 바깥에 선언한다.
        var allResults = new List<ResultRow>();
        var allRaw = new List<RawLogRow>();
        var blockSeries = new List<BlockSeries>();
        // 사용자 요청 : crossover 계산이 실패한 블록이 있어도 실험을 중단하지 않고 다음 블록으로 계속
        // 진행하되, 어느 블록에서 왜 실패했는지 측정 완료 팝업에 표시하기 위해 모아둔다.
        var blockErrors = new List<(int BlockNo, int TempC, string Message)>();
        // 사용자 보고 : 정지(Stop) 시 직전 블록이 Dry였는데도 ApplySafetyStop이 무조건 1분짜리 Dry
        // 퍼지(RunPumpPurgeAsync)를 돌려 펌프가 계속 도는 것처럼 보였다 - 이 퍼지는 원래 Wet 경로에
        // 남은 액체를 정리하기 위한 것이라 Dry 상태에서 정지할 때는 불필요하다. 현재 블록이 Wet인지
        // 기억해뒀다가 catch/성공 경로 어디서 정지하든 ApplySafetyStop에 전달한다.
        bool currentBlockIsWet = false;

        try
        {
            state.StatusText = "Running process.pcs pre-operation (nitrogen purging)...";
            await RunProcessPcsAsync(recipe, expId, ct);

            // cht_Main : 레시피 블록을 누적해서 겹쳐 그리므로, 모든 블록이 같은 축(최댓값 기준)을
            // 공유하도록 작업 시작 시 1회만 축을 잡는다(블록마다 다시 잡으면 이전 곡선이 틀어져 보인다).
            // 사용자 요청 : 레시피 블록들 중 가장 높은 압력이 차트 세로축 맨 위에서 30px 아래 지점에
            // 그려지도록 축의 최댓값을 잡는다(예전엔 ×1.1 비율 여백).
            double globalMaxPressure = recipe.Blocks.Max(b => b.Pressure) * AppState.PlotHeight / (AppState.PlotHeight - 30.0);
            double globalMaxTime = Math.Max(3600, recipe.IntervalSec * 300);
            state.ResetChartForRecipe(globalMaxPressure, globalMaxTime);

            for (int i = 0; i < recipe.Blocks.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var block = recipe.Blocks[i];
                int blockNo = i + 1;
                double pressureTolerance = state.PressureToleranceBar;
                state.SetActiveBlock(i);
                currentBlockIsWet = block.IsWet;
                MeasurementRepository.InsertRecipeBlock(expId, blockNo, block.Temperature, block.Pressure, block.IsWet);
                // 사용자 요청 : Hst 화면 History/Log에 표시할 장비 이벤트 - 레시피 블록 측정 시작.
                MeasurementRepository.InsertEvent($"Recipe block {blockNo}/{recipe.Blocks.Count} started: {block.Temperature}C, {block.Pressure}bar, {(block.IsWet ? "Wet" : "Dry")}");

                // 사용자 요청 : 온도를 먼저 맞춘 뒤 가스를 채운다(원래 루틴으로 되돌림) - 온도 도달까지
                // 몇 시간씩 걸리는 경우, 가스를 먼저 채워두면 그 긴 대기 시간 동안 압력이 새어나가
                // 정작 측정을 시작할 때는 목표 압력에서 한참 떨어져 있는 문제가 있었다. 가스는 온도가
                // 다 맞춰진 직후, 측정 시작 직전에 채워야 채운 압력이 그대로 유지된 채 측정에 들어간다.
                bool prevWasWet = i > 0 && recipe.Blocks[i - 1].IsWet;

                // 사용자 요청 : 다음(이번) 블록이 Wet으로 바뀌는 시점(Dry->Wet 전환 또는 처음부터 Wet)이면,
                // 온도 안정화를 기다리기 전에 가장 먼저 펌프부터 켠다 - 펌프 기동(액체가 Cell까지 도달하는
                // 물리적 시간, 최소 1분)이 온도 안정화 대기와 겹쳐 진행되어 전체 소요 시간이 줄어든다.
                // 실제 Cell 개방(RunDryToWetTransitionAsync)은 여전히 온도가 다 맞춰진 뒤에 한다 - 여기서는
                // 펌프만 미리 켜둔다.
                DateTime? pumpOnUtc = null;
                if (block.IsWet && !prevWasWet)
                {
                    state.StatusText = $"Recipe {blockNo}/{recipe.Blocks.Count} - Starting pump ahead of Dry->Wet transition";
                    hw.SetPump(state.MainFlowRate, true);
                    state.IsPumpRunning = true;
                    pumpOnUtc = DateTime.UtcNow;
                }

                state.StatusText = $"Recipe {blockNo}/{recipe.Blocks.Count} - Waiting for Cell temperature {block.Temperature}C (tolerance +/-{TempToleranceC:0}C)";

                await WaitForCellCooldownIfNeededAsync(expId, block.Temperature, $"Recipe {blockNo}/{recipe.Blocks.Count}", ct);

                // 버그 수정 : hw.SetTemp/TempRun은 하드웨어 레지스터만 쓰고 AppState.SetTemp/IsTempRunning은
                // 건드리지 않아, DT 수동조작 등으로 남아있던 이전(예: 낮은) SetTemp 값이 그대로 남는다.
                // AppState.PresentTemp의 상시 과열 감시(SetTemp 기준 ±5%)가 이 낡은 값을 그대로 써서,
                // 실제로는 정상 범위인 PV를 "과열"로 오판해 즉시 TempStop() 시켜버린 사고(레시피 목표
                // 35도, PV 33도인데 히터가 꺼져 있던 사례)가 있었다 - block.Temperature로 함께 맞춘다.
                state.SetTemp = block.Temperature;
                state.IsTempRunning = true;
                hw.SetTemp(block.Temperature);
                // 사용자 보고("DT 화면 : Run/Stop 토글은 ON인데 Fan/히터 출력이 안 켜짐") : EnsureTempSafeOutputConfig
                // (Operating Type/Stop MV/Manual Reset)도 SetTemp/TempRun과 같은 RS-485 단발성 쓰기라 유실될
                // 수 있다 - 실제로 반영됐는지 다시 읽어 확인하고, 반영될 때까지 재시도한다(레시피가 몇 시간
                // 걸릴 수 있는데 이 설정이 안 먹으면 그동안 히터가 전혀 안 켜질 수 있어 안전상 중요하다).
                // 사용자 요청(RS-485 이벤트 기반 재설계) : 안전설정/RUN 반영 확인은 더 이상 이 자리에서
                // 직접 통신하며 기다리지 않는다 - HardwareCommunicationService.Poll()이 백그라운드에서
                // 계속 조정하고, 여기서는 캐시값이 목표와 같아질 때까지 가볍게 기다리기만 한다.
                hw.TempRun(); // 목표(RUN)를 세팅 - 이미 위 hw.SetTemp(block.Temperature)로 SV도 세팅됨.
                await hw.WaitUntilAppliedAsync(() => hw.IsSafeConfigApplied(), ct);
                await hw.WaitUntilAppliedAsync(() => hw.IsRunStopApplied(TM2_22CB.VAL_RUN), ct);
                // 사용자 요청 : 온도 도달 판정은 1초 간격으로(EMG 등 안전조건은 내부적으로 여전히 500ms).
                // 사용자 보고 : EnsureTempSafeOutputConfig(레지스터 3개 추가 쓰기)를 resend(10초 간격)에도
                // 넣으면 매번 통신 지연이 생긴다 - 블록 시작 시 1회만 강제하고, resend는 기존처럼 SetTemp/
                // TempRun 재전송만 한다(통신 유실 대비용이라 안전설정까지 매번 다시 쓸 필요는 없다).
                // 사용자 요청 : 도달 판정은 CH1(Cell, 히터가 직접 붙어있는 채널) 목표온도 ±1℃로 한다.
                await WaitForSetpointAsync(expId, () => state.PresentTemp, block.Temperature, $"Recipe {blockNo}/{recipe.Blocks.Count} - 온도(Cell)", ct, pollMs: 1000,
                    resend: () => { hw.SetTemp(block.Temperature); hw.TempRun(); });

                // 사용자 요청(원래 루틴으로 되돌림) : 온도가 다 맞춰진 뒤에야 가스를 채운다 - 측정 시작
                // 직전에 채워야 온도 도달까지 오래 걸려도 채운 압력이 새지 않고 그대로 유지된다. 직전
                // 블록과 Dry/Wet이 같으면 기존과 동일하게 동작하고, Dry->Wet으로 바뀌는 시점에만 별도의
                // 습윤화 준비 시퀀스(RunDryToWetTransitionAsync)를 수행한다. 첫 블록은 비교할 "직전"이
                // 없으므로 시스템 기본 상태(Dry)에서 시작한다고 본다.
                if (block.IsWet && !prevWasWet)
                {
                    await RunDryToWetTransitionAsync(expId, block, pumpOnUtc!.Value, pressureTolerance, ct);
                }
                else
                {
                    if (block.IsWet)
                    {
                        // 사용자 요청 : Main 화면 Flow Rate(MainFlowRate)는 DT 화면 Pump SV(SetPump)와
                        // 독립적인 값이다 - Main 측정은 MainFlowRate로 펌프를 구동한다.
                        // 사용자 보고("Wet 펌프가 이미 돌고 있는데 30도 측정 시작하는 순간 소음/떨림") 조사 :
                        // 이전 블록도 Wet이면 펌프가 이미 같은 속도로 계속 돌고 있는데도 여기서 SetPump를
                        // 다시 호출해 RUN 명령을 또 내려보냈다 - HardwareCommunicationService의 중복
                        // 방지(_lastSentPump 비교)를 믿고 "같은 값이라 무해하다"고 가정했었지만, 실제로는
                        // 이미 돌고 있는 축에 RUN 명령을 다시 내리는 것 자체가 드라이버 쪽에서 순간
                        // 재동기화를 일으켜 소음/떨림의 원인이 될 수 있다 - 이미 펌프가 돌고 있다고
                        // 확인되면(state.IsPumpRunning) 아예 다시 호출하지 않는다.
                        if (!state.IsPumpRunning) hw.SetPump(state.MainFlowRate, true);
                        state.IsPumpRunning = true;
                    }
                    else
                    {
                        // 사용자 요청 : Dry 모드 블록에서는 펌프를 가동하지 않는다.
                        hw.PumpStop();
                        state.IsPumpRunning = false;
                    }
                    // 압력 허용범위 상한보다 0.1bar 높게 채워 과도상태를 측정 전에 지나가게 한다.
                    double tankTarget = block.Pressure + pressureTolerance + 0.1;
                    await FillCellToTargetAsync(expId, tankTarget, $"Recipe {blockNo}/{recipe.Blocks.Count}", ct);
                }

                // 사용자 요청 : 측정은 Cell을 막아서(밀폐) 압력 감쇠를 보는 것이므로, 측정 시작 전에
                // Cell 밸브를 반드시 닫는다.
                state.CellOn = false;

                // 사용자 요청 : 탱크 압력이 채워지지 않는 문제로 이 루틴을 임시 비활성화(주석처리) - 나중에
                // 다시 수정 예정. Cell을 채우고 닫은 상태에서 Cell 압력이 block 압력+1bar를 넘으면, 측정을
                // 시작하기 전에 Vent 밸브를 100ms씩 열었다 닫았다(펄스)를 반복해 1bar 이하로 낮추는 로직.
                // await TrimCellPressureWithVentPulsesAsync(expId, block.Pressure + 1.0, ct);

                double measureStopPressure = PressureTolerance.WindowAround(block.Pressure, pressureTolerance).LowBar;
                state.StatusText = $"Recipe {blockNo}/{recipe.Blocks.Count} - Measuring (m_dCellP -> {measureStopPressure:0.0}bar)";
                state.StartChartBlock(blockNo, $"{block.Temperature}°C", block.IsWet, RecipeBlockDisplay.ColorForTemp(block.Temperature));
                // 버그 수정 : Time을 측정이 다 끝난 뒤 이 for문에서 DateTime.Now로 매기면(루프가 순식간에
                // 도니) 한 블록의 모든 행이 "측정이 끝난 시각"으로 전부 동일하게 찍혔다(사용자 보고 : 2번째
                // 블록의 모든 시간이 종료시간으로 표시됨). 블록 시작 시각을 미리 잡아두고 tSeries(경과초)를
                // 더해 각 행의 실제 측정 시각을 계산한다.
                DateTime blockStartTime = DateTime.Now;
                var (tSeries, pSeries, temp1Series) = await MeasureDecayRealAsync(expId, state, recipe.IntervalSec, measureStopPressure, ct);
                // 사용자 요청 : Wet 펌프는 한 번 켜지면 측정이 끝나거나(ApplySafetyStop) 정지할 때까지
                // 계속 켜져 있어야 한다 - 다음 블록도 Wet이면 여기서 끄지 않고 그대로 둔다(다음 블록의
                // "else" 분기가 같은 속도로 다시 세팅할 뿐 실제로 멈췄다 도는 게 아니다). Dry 블록에서만
                // (원래 이미 꺼져 있어야 하지만 안전하게 재확인 차원으로) 끈다.
                if (!block.IsWet)
                {
                    hw.PumpStop();
                    state.IsPumpRunning = false;
                }

                var blockRaw = new List<RawLogRow>();
                for (int k = 0; k < tSeries.Count; k++)
                    blockRaw.Add(new RawLogRow { Index = k, Time = blockStartTime.AddSeconds(tSeries[k]), Temperature = temp1Series[k], Pressure = pSeries[k] });
                MeasurementRepository.InsertRawLogBatch(expId, blockNo, blockRaw);
                allRaw.AddRange(blockRaw);
                blockSeries.Add(new BlockSeries(blockNo, block.Temperature, tSeries, pSeries));

                // 사용자 요청 : 이 블록 측정 중에 정지됐다면(MeasureDecayRealAsync가 부분 데이터를 반환한
                // 경우) 방금 모은 raw 데이터는 위에서 이미 저장했으니, 불완전한 데이터로 crossover를
                // 계산하지 않고(결과가 왜곡될 수 있음) 여기서 취소를 전파해 catch에서 지금까지의 블록들을
                // xlsx/PDF로 저장하도록 한다.
                ct.ThrowIfCancellationRequested();

                var (lo, hi) = PressureTolerance.WindowAround(block.Pressure, pressureTolerance);
                // 사용자 요청 : 압력 변화 지점 부족 등으로 이 블록의 crossover 계산이 실패해도 실험
                // 전체를 중단하지 않는다 - 계산값 자리에 오류 사유를 남기고 다음 블록으로 진행한다.
                ResultRow resultRow;
                try
                {
                    var result = CrossoverCalculator.Compute(tSeries, pSeries, areaM2, recipe.CellVolumeDm3,
                        recipe.ThicknessUm, block.Temperature, PressureOffsetBar, lo, hi);
                    // 사용자 요청 : 측정값(결과)은 소수점 2째자리까지 계산해서 저장한다.
                    resultRow = new ResultRow
                    {
                        ExpId = expId,
                        BlockNo = blockNo,
                        FluxUmolM2S = Math.Round(result.FluxUmolM2S, 2),
                        PermeanceGpu = Math.Round(result.PermeanceGpu, 2),
                        PermeabilityBarrer = Math.Round(result.PermeabilityBarrer, 2),
                        DpBar = Math.Round(result.DpBar, 2),
                        NPointsWindow = result.NPointsWindow,
                        EosModel = result.EosModel,
                    };
                    state.SetChartBlockResult(blockNo, result.FluxUmolM2S, result.PermeanceGpu, result.PermeabilityBarrer); // 사용자 요청 : Hst 화면처럼 블록이 끝나면 결과값을 범례 앞에 바로 표시한다.
                    MeasurementRepository.InsertEvent($"Recipe block {blockNo}/{recipe.Blocks.Count} finished: Flux {result.FluxUmolM2S:0.0}, Permeance {result.PermeanceGpu:0.000}, Permeability {result.PermeabilityBarrer:0.0}");
                }
                catch (Exception ex)
                {
                    resultRow = new ResultRow { ExpId = expId, BlockNo = blockNo, ErrorMessage = ex.Message };
                    blockErrors.Add((blockNo, block.Temperature, ex.Message));
                    state.StatusText = $"Recipe {blockNo}/{recipe.Blocks.Count} - Calculation failed ({ex.Message}), continuing to next block";
                    MeasurementRepository.InsertEvent($"Recipe block {blockNo}/{recipe.Blocks.Count} calculation failed: {ex.Message}");
                }
                MeasurementRepository.InsertResult(expId, blockNo, resultRow);
                allResults.Add(resultRow);

                // 측정이 목표압력-PressureTolerance에서 끝나므로 다음 블록 전에 Tank/Cell을 배기한다.
                state.StatusText = $"Recipe {blockNo}/{recipe.Blocks.Count} - Measurement finished, venting Tank/Cell gas";
                state.CellOn = true;
                state.VentOn = true;
                await WaitForFullyVentedAsync(expId, ct);
                state.CellOn = false;
                state.VentOn = false;
            }
            state.FinishChartBlocks(); // 마지막 블록도 더 이상 진행 중이 아니므로 과거(40%) 취급
        state.SetActiveBlock(0); // pn_subRcp 선택 표시를 첫 블록으로 되돌림(사용자 요청: 완료 후 첫 블록이 선택된 상태)

            await CoolToThirtyAsync(expId, ct);
            ApplySafetyStop(currentBlockIsWet); // sw.md Work Start 완료 후 : 온도/펌프 정지, 밸브 안전상태(N2/H2/Cell 닫힘, Vent 개방) 복귀

            var xlsxPath = FilePaths.OutputXlsxPath(rawFileName);
            OutputWorkbook.Save(xlsxPath, allResults, allRaw, recipe, info);

            state.StatusText = "Generating PDF report...";
            var pdfPath = FilePaths.OutputPdfPath(rawFileName);
            PdfReportBuilder.Build(pdfPath, expRecord, recipe, allResults, blockSeries, state.PressureToleranceBar);

            info.LastRawFileName = rawFileName;
            info.LastRecipeName = recipe.Name;
            InfoFile.Save(info, FilePaths.InfoPcsPath);

            state.StatusText = $"Measurement completed - {rawFileName}.xlsx / .pdf saved";
            MeasurementRepository.InsertEvent($"Measurement completed: {rawFileName}");
            // 사용자 요청 : 계산 실패한 블록이 있으면 완료 팝업에 어느 블록에서 왜 실패했는지 표시한다.
            state.ShowWorkCompletePopup(xlsxPath, pdfPath, errorSummary: BuildBlockErrorSummary(blockErrors)); // 사용자 요청 : DT 저장 완료 팝업과 같은 방식으로 표시
        }
        catch (OperationCanceledException)
        {
            ApplySafetyStop(currentBlockIsWet);
            state.SetActiveBlock(0); // 중지도 "완료 후"와 동일하게 pn_subRcp 선택 표시를 첫 블록으로 되돌림
            MeasurementRepository.InsertAlarm(expId, "USER_STOP", "작업이 중지되었습니다.");

            // 사용자 요청 : recipe block 수행 단계에서 정지했다면 그때까지 모은 측정 기록은 저장한다.
            // 완료된 블록이 하나도 없으면(allRaw가 비어있으면) 저장할 데이터 자체가 없으므로 건너뛴다.
            if (allRaw.Count > 0)
            {
                state.FinishChartBlocks();
                var xlsxPath = FilePaths.OutputXlsxPath(rawFileName);
                OutputWorkbook.Save(xlsxPath, allResults, allRaw, recipe, info);

                var pdfPath = FilePaths.OutputPdfPath(rawFileName);
                PdfReportBuilder.Build(pdfPath, expRecord, recipe, allResults, blockSeries, AppState.Instance.PressureToleranceBar);

                info.LastRawFileName = rawFileName;
                info.LastRecipeName = recipe.Name;
                InfoFile.Save(info, FilePaths.InfoPcsPath);

                state.StatusText = $"Work stopped - {rawFileName}.xlsx / .pdf saved up to the stop point";
                if (!state.Emg)
                    state.ShowWorkCompletePopup(xlsxPath, pdfPath, "Measurement stopped - data up to the stop point saved", BuildBlockErrorSummary(blockErrors));
            }
            throw;
        }
        catch (Exception)
        {
            // 사용자 보고 : 작업 중 예상치 못한 오류가 나면(예: 크로스오버 계산 실패가 블록 단위로
            // 처리되기 전 버전에서처럼) 이 catch(OperationCanceledException) 블록을 거치지 않고 그대로
            // 위(MainViewModel)로 튀어 ApplySafetyStop이 호출되지 않았다 - 히터/펌프가 켜진 채로 남는 원인.
            // 어떤 예외든 최소한 안전정지는 반드시 수행한 뒤 그대로 전파한다(팝업 메시지는 상위에서 표시).
            ApplySafetyStop(currentBlockIsWet);
            // 사용자 요청("260907b_NR212" 사례) : 이런 예외 때문에 xlsx/pdf가 아예 저장되지 못해도,
            // 블록별로 이미 DB(TB_RAW_LOG/TB_RESULT)에 저장된 데이터는 남아있으므로 그걸로 복구 저장한다.
            TrySaveFromDatabase(expId, expRecord, recipe, rawFileName, info);
            throw;
        }
    }

    // 사용자 요청 : Work 도중 예상 못한 예외로 정상 저장 경로(성공/사용자중지)를 못 탄 경우, DB에 남은
    // 데이터만으로 xlsx/pdf를 만들어 저장한다. MeasurementRepository의 조회 메서드로 DB에서 다시
    // 읽어온다 - 이 복구 저장 자체가 실패해도(예: 저장할 데이터가 아예 없음) 원래 예외 전파는 막지 않는다.
    private static void TrySaveFromDatabase(string expId, ExperimentRecord expRecord, RecipeData recipe, string rawFileName, InfoData info)
    {
        try
        {
            var results = MeasurementRepository.GetResults(expId);
            var raw = MeasurementRepository.GetRawLogRows(expId);
            if (raw.Count == 0) return; // 저장할 데이터 자체가 없으면 건너뛴다(사용자 요청 : 빈 파일을 만들지 않음).

            var blockSeries = MeasurementRepository.GetRawLog(expId)
                .GroupBy(r => r.BlockNo)
                .Select(g => new BlockSeries(g.Key, g.First().TempC, g.Select(r => r.SeqIndex * (double)recipe.IntervalSec).ToList(), g.Select(r => r.PressureBar).ToList()))
                .OrderBy(s => s.BlockNo)
                .ToList();

            var xlsxPath = FilePaths.OutputXlsxPath(rawFileName);
            OutputWorkbook.Save(xlsxPath, results, raw, recipe, info);

            var pdfPath = FilePaths.OutputPdfPath(rawFileName);
            PdfReportBuilder.Build(pdfPath, expRecord, recipe, results, blockSeries, AppState.Instance.PressureToleranceBar);

            info.LastRawFileName = rawFileName;
            info.LastRecipeName = recipe.Name;
            InfoFile.Save(info, FilePaths.InfoPcsPath);

            AppState.Instance.ShowWorkCompletePopup(xlsxPath, pdfPath, "측정 중 오류로 중단 - DB에 남은 데이터로 저장됨");
        }
        catch
        {
            // 복구 저장 자체가 실패해도 원래 예외(호출부의 throw)가 그대로 전파되도록 여기서 삼킨다.
        }
    }

    // 사용자 요청 : crossover 계산이 실패한 블록들을 "Recipe N번 블록(온도℃): 사유" 형식으로 모아
    // 측정 완료 팝업에 보여준다.
    private static string BuildBlockErrorSummary(List<(int BlockNo, int TempC, string Message)> blockErrors) =>
        blockErrors.Count == 0 ? "" : string.Join("\n", blockErrors.Select(e => $"Recipe {e.BlockNo}번 블록({e.TempC}℃) 계산 실패: {e.Message}"));

    // process.pcs 라인을 순차 해석한다(VN/SPT/VC/VV, DT). sw.md "process code" 절 명령셋 중
    // 이 파일에서 실제로 쓰이는 것만 처리(ST/PT/SPC/PTP/PCP/VH/FR은 recipe.rcp 실행 단계에서 별도 처리).
    // 사용자 요청 : 질소 퍼지 목표압력(SPT)과 반복 횟수는 더 이상 process.pcs 파일에 고정된 값이 아니라
    // 현재 recipe의 N2PressureBar/PurgeCount를 따른다 - 템플릿은 퍼지 사이클(DT 제외)을 1회만 기술하고,
    // 그 사이클을 recipe.PurgeCount번 반복 실행한다.
    private async Task RunProcessPcsAsync(RecipeData recipe, string expId, CancellationToken ct)
    {
        var state = AppState.Instance;
        // 사용자 보고 : 정지 후 다시 시작하면 Vent가 계속 열려있는 채로 N2 퍼징이 시작돼 가스가 채워지지
        // 않고 그대로 새어나갔다 - 정지 시 ApplySafetyStop이 안전을 위해 VentOn=true로 남겨두는데,
        // N2On/H2On=true는 Vent를 자동으로 닫아주지 않는다(반대 방향 인터락만 있음: VentOn=true가
        // N2/H2On=false를 강제). 예비동작을 시작하기 전에 Vent를 명시적으로 닫는다.
        state.VentOn = false;
        var cycleLines = new List<ProcessCodeLine>();
        foreach (var line in ProcessCodeFile.Load(FilePaths.ProcessPcsPath))
        {
            // 이전 버전과의 파일 호환을 위해 DT 라인은 인식만 하고 실행하지 않는다.
            if (line.Command == "DT") continue;
            if (!line.IsCommentOnly) cycleLines.Add(line);
        }

        // 사용자 요청 : 예비동작(recipe 실행 전 N2 퍼지) 중에는 상태 텍스트가 처음 한 번만 표시되고
        // 이후 몇 회차/어느 단계에서 대기 중인지 전혀 갱신되지 않아 "계속 대기중"으로만 보였다.
        // 사이클/단계가 바뀔 때마다 갱신해 몇 단계인지, 무엇을 기다리는지 보이도록 한다.
        // 사용자 요청 : N2 충전 후의 Vent닫기/Cell열기(10초)/Cell닫기+Vent열기 세척 펄스는 Fuzz Count와
        // 별개로 "매 Fuzz Count 회차마다 고정 3번" 반복한다(Fuzz Count 자체를 3으로 맞추라는 뜻이 아님).
        const int VentCellPulseCount = 3;
        int purgeCount = Math.Max(1, recipe.PurgeCount);
        for (int cycle = 0; cycle < purgeCount; cycle++)
        {
            int cycleNo = cycle + 1;
            string stage = $"Pre-operation (N2 purge) cycle {cycleNo}/{purgeCount}";
            foreach (var line in cycleLines)
            {
                ct.ThrowIfCancellationRequested();
                switch (line.Command)
                {
                    case "VN":
                        state.N2On = line.Value.Trim() == "1";
                        state.StatusText = $"{stage} - N2 valve {(state.N2On ? "opened" : "closed")}";
                        break;
                    case "SPT":
                        // 버그 수정 : 예측식만 믿고 그 시간만큼만 열었다 닫으니 실측이 예측의 절반 정도만
                        // 들어가는 현상이 확인됐다 - 압력 센서로 직접 목표 도달을 확인하며 기다리고,
                        // 예측식은 상한 시간(타임아웃) 계산에만 안전판으로 쓴다.
                        double n2Predicted = PredictN2ValveOpenSeconds(recipe.N2PressureBar, state.TankPressure);
                        state.StatusText = $"{stage} - Tank pressure (N2 purging) rising to {recipe.N2PressureBar:0.0}bar (predicted {n2Predicted:0.0}s)";
                        await WaitForPressureOrPredictedTimeoutAsync(expId, () => state.TankPressure, recipe.N2PressureBar, isN2: true, $"{stage} - Tank pressure (N2 purging)", ct);
                        break;
                }
            }

            for (int pulse = 1; pulse <= VentCellPulseCount; pulse++)
            {
                string pulseStage = $"{stage} - Vent/Cell flush {pulse}/{VentCellPulseCount}";
                // 사용자 요청 : Cell 밸브를 열기 전에 Vent 밸브를 먼저 닫는다 - Vent는 NO(상시열림) 밸브라
                // "닫는다"도 능동 동작(DO 신호)이 필요하다(VentOn=false가 그 신호를 보낸다).
                state.StatusText = $"{pulseStage} - Closing Vent valve";
                state.VentOn = false;

                state.CellOn = true;
                await DelayWithSafetyChecksAsync(expId, 5, ct, $"{pulseStage} - Cell valve open");

                // 버그 수정 : Vent를 연 직후(await 없이) 곧바로 다음 펄스의 "Vent 폐쇄"로 넘어가면
                // 실제로 가스가 빠질 시간이 없어(수 ms 안에 다시 닫힘) 압력이 전혀 변하지 않았다
                // (사용자 보고 : "vent 열렸다는 메시지도 없고 Tank/Cell 압력도 안 변함"). Cell 개방과
                // 동일하게 5초 동안 실제로 열려있게 한다.
                state.CellOn = false;
                state.VentOn = true;
                await DelayWithSafetyChecksAsync(expId, 5, ct, $"{pulseStage} - Vent valve open");
            }

            // 사용자 요청 : Fuzz Count 회차가 끝날 때마다(마지막 회차뿐 아니라 매 회차) Cell+Vent 밸브를
            // 모두 열어 Tank 가스가 0.1bar 밑으로 내려갈 때까지 완전히 배출한다.
            state.StatusText = $"{stage} - Fully venting Tank/Cell";
            state.CellOn = true;
            state.VentOn = true;
            await WaitForFullyVentedAsync(expId, ct);
            // 다음 회차(N2 재충전)든 recipe block 측정이든 밸브를 처음부터 다시 여닫으므로, 넘어가기
            // 전에 깨끗한 상태(둘 다 폐쇄)로 되돌려 둔다 - Vent를 열어둔 채로 넘어가면 이후 압력이
            // 그대로 새어나간다.
            state.CellOn = false;
            state.VentOn = false;
        }
    }

    // 설정값(온도) 도달을 pollMs 간격으로 폴링 대기(기본 500ms). 허용오차 ±10%(목표값 대비).
    // 사용자 요청 : 온도 도달까지 무한정 기다린다 - 기존의 60분 타임아웃 시 알람을 띄우고 재시작하던
    // 동작을 없앴다(열평형 판정을 실측 오차 비교로 바꾸면서 더 이상 시간 기반으로 끊을 필요가 없어짐).
    // 사용자 요청 : 온도 도달 판정은 1초(1000ms) 간격으로 늦추되, EMG 등 안전조건 확인은 그 안에서도
    // 항상 500ms 간격을 유지한다 - pollMs가 500보다 크면 500ms씩 나눠 기다리며 그 사이에도 안전조건을 확인한다.
    // 버그 수정 : 블록 시작 시 SetTemp/Run(또는 SetPump 등)을 "한 번만" 보내는데, 그 순간 RS-485가 우연히
    // 통신 오류/일시 단절 상태면 명령이 조용히 유실되고 재시도가 없어 실제로는 아무 명령도 못 받은 채
    // 방치될 수 있었다(레시피 목표 35도인데 히터가 전혀 동작하지 않고 오히려 온도가 계속 떨어지던 사례).
    // resend를 주면 10초 간격으로 같은 명령을 재전송한다(멱등 - 여러 번 보내도 무해).
    private async Task WaitForSetpointAsync(string expId, Func<double> readCurrent, double target, string label, CancellationToken ct, int pollMs = 500, Action? resend = null)
    {
        var state = AppState.Instance;
        var resendSw = Stopwatch.StartNew();
        while (Math.Abs(readCurrent() - target) > TempToleranceC)
        {
            ct.ThrowIfCancellationRequested();
            CheckSafetyConditions(expId, ct);
            // 사용자 요청 : 대기 중에도 현재/목표값이 계속 갱신되어 "어디서 대기중인지" 알 수 있게 한다.
            state.StatusText = $"Waiting for {label} (target {target:0.0}, current {readCurrent():0.0})";
            if (resend != null && resendSw.Elapsed.TotalSeconds >= 10)
            {
                resend();
                resendSw.Restart();
            }
            await Task.Delay(500, ct);
            for (int waited = 500; waited < pollMs; waited += 500)
            {
                ct.ThrowIfCancellationRequested();
                CheckSafetyConditions(expId, ct); // 500ms마다 EMG 등 안전조건 확인
                await Task.Delay(500, ct);
            }
        }
    }

    // 히터는 가열만 가능하므로, CH1 실측값이 목표보다 높을 때 온도제어를 멈추고 냉각을 기다린다.
    private async Task WaitForCellCooldownIfNeededAsync(string expId, double targetTemp, string label, CancellationToken ct)
    {
        var state = AppState.Instance;
        var hw = HardwareCommunicationService.Instance;
        bool needsCooldown = state.PresentTemp > targetTemp;
        if (!needsCooldown)
        {
            state.FanOn = false;
            return;
        }

        state.FanOn = true;
        hw.TempStop();
        state.IsTempRunning = false;
        while (state.PresentTemp > targetTemp)
        {
            ct.ThrowIfCancellationRequested();
            CheckSafetyConditions(expId, ct);
            state.StatusText = $"{label} - Cooling to {targetTemp:0.0}C (Cell {state.PresentTemp:0.0}C)...";
            await Task.Delay(1000, ct);
        }
        state.FanOn = false;
    }

    private async Task CoolToThirtyAsync(string expId, CancellationToken ct)
    {
        var state = AppState.Instance;
        var hw = HardwareCommunicationService.Instance;

        hw.SetTemp(30);
        state.SetTemp = 30;
        hw.TempStop();
        state.IsTempRunning = false;
        state.IsCh1Running = false;

        if (state.PresentTemp <= 30)
        {
            state.FanOn = false;
            return;
        }

        state.FanOn = true;
        while (state.PresentTemp > 30)
        {
            ct.ThrowIfCancellationRequested();
            CheckSafetyConditions(expId, ct);
            state.StatusText = $"Cooling to 30C - current temperature {state.PresentTemp:0.0}C";
            await Task.Delay(500, ct);
        }

        state.FanOn = false;
    }

    // 사용자 요청 : 예비동작 마지막 회차에서 Cell+Vent를 모두 열어 Tank/Cell을 "완전히" 비울 때 쓴다.
    private async Task WaitForFullyVentedAsync(string expId, CancellationToken ct)
    {
        var state = AppState.Instance;
        var hw = HardwareCommunicationService.Instance;
        var sw = Stopwatch.StartNew();
        while (state.TankPressure > 0.1 || state.CellPressure > 0.1)
        {
            ct.ThrowIfCancellationRequested();
            CheckSafetyConditions(expId, ct);
            if (sw.Elapsed.TotalMinutes >= TimeoutMinutes)
            {
                HandleAlarm(expId, "N2_ERROR", "Tank/Cell full vent timeout (over 60 min)", ct);
                sw.Restart();
            }
            await Task.Delay(100, ct);
            hw.RefreshPressuresNow();
        }
    }

    // 사용자 요청 : 직전 블록이 Dry였다가 이번 블록에서 Wet으로 바뀌면, 평소(H2를 열어 목표압력까지
    // 올리는) 경로 대신 습윤화(wetting) 준비 시퀀스를 먼저 수행한다.
    // 1) 펌프는 이미 켜져 있다(호출부가 온도 안정화를 기다리기 전에 먼저 켜둠 - 사용자 요청 : 온도
    //    안정화 대기와 겹쳐 진행해 전체 소요 시간을 줄인다) - 여기서는 그 시점(pumpOnUtc)부터 액체가
    //    Cell까지 도달하는 데 필요한 최소 1분이 지났는지만 확인하고, 모자란 만큼만 마저 기다린다(온도
    //    안정화가 1분보다 오래 걸렸다면 이미 충분히 지났으므로 추가로 기다리지 않는다).
    // 2) H2 밸브를 열어 Tank 압력이 (recipe 목표압력+0.2bar)를 넘을 때까지 대기(2분 타임아웃), 넘으면 즉시 닫음
    // 3) 2초 대기
    // 4) Cell 밸브를 열고 Tank-Cell 압력이 같아질 때까지 최소 1분/최대 2분(타임아웃) 대기
    private async Task RunDryToWetTransitionAsync(string expId, RecipeBlockData block, DateTime pumpOnUtc, double pressureTolerance, CancellationToken ct)
    {
        int remainingSec = 60 - (int)(DateTime.UtcNow - pumpOnUtc).TotalSeconds;
        if (remainingSec > 0)
        {
            await DelayWithSafetyChecksAsync(expId, remainingSec, ct, "Dry->Wet 전환 - 펌프 기동 후 Cell까지 도달 대기 중");
        }

        // Tank 채우기 목표는 측정 윈도우 상한보다 0.1bar 높게 설정해 과도상태가
        // 측정 윈도우에 진입하기 전에 지나가도록 한다.
        double tankTarget = block.Pressure + pressureTolerance + 0.1;
        await FillCellToTargetAsync(expId, tankTarget, "Dry->Wet 전환", ct, TimeSpan.FromMinutes(1), postFillDelayMs: 2000);
    }

    // 사용자 요청 : Tank를 채운 뒤 Cell 밸브를 열어 평형을 맞춰도 Cell 압력이 목표(tankTarget)에 못
    // 미치면(Cell 부피가 커서 한 번의 평형으로는 부족한 경우 등), Cell을 닫고 Tank를 다시 채운 뒤
    // Cell을 열어 맞추기를 최대 3회까지 반복한다. 반대로 목표를 0.2bar 넘게 초과하면(예: block 압력
    // +0.5bar가 목표인데 +0.7bar 이상으로 넘침) Cell 밸브를 닫은 상태에서 Vent 밸브를 수십ms 짧게
    // 펄스로 열어 미세하게 덜어내기를 최대 3회까지 반복한다.
    private async Task FillCellToTargetAsync(string expId, double tankTarget, string label, CancellationToken ct, TimeSpan? equalizationHold = null, int postFillDelayMs = 0)
    {
        var hw = HardwareCommunicationService.Instance;
        var state = AppState.Instance;
        TimeSpan hold = equalizationHold ?? TimeSpan.FromSeconds(10);
        const int MaxFillAttempts = 3;

        for (int attempt = 1; attempt <= MaxFillAttempts; attempt++)
        {
            double h2Predicted = PredictH2ValveOpenSeconds(tankTarget, state.TankPressure);
            state.StatusText = $"{label} - Tank pressure rising to {tankTarget:0.0}bar (predicted {h2Predicted:0.0}s)";
            state.H2On = true;
            await WaitForPressureOrPredictedTimeoutAsync(expId, () => state.TankPressure, tankTarget, isN2: false, $"{label} - Tank pressure", ct);
            await CloseH2AndConfirmAsync(tankTarget, ct);

            if (postFillDelayMs > 0) await Task.Delay(postFillDelayMs, ct);

            // 사용자 요청 : 재충전 후 재시도(attempt>1)는 이미 한 번 평형을 맞춰둔 상태에서 부족한 만큼만
            // 살짝 더 채운 것이므로, 처음과 같은 긴 유지시간(Dry->Wet 1분 등)을 다시 채울 필요 없이
            // 2초만 재확인한다 - 처음(attempt==1)에만 원래 유지시간을 쓴다.
            TimeSpan holdForAttempt = attempt == 1 ? hold : TimeSpan.FromSeconds(2);
            state.StatusText = $"{label} - Waiting for Tank/Cell pressure equalization";
            state.CellOn = true;
            await WaitForEqualizationHoldAsync(expId, holdForAttempt, ct);

            if (state.CellPressure >= tankTarget || attempt >= MaxFillAttempts) break;

            state.StatusText = $"{label} - Cell pressure {state.CellPressure:0.0}bar below target ({tankTarget:0.0}bar), refilling ({attempt}/{MaxFillAttempts})";
            state.CellOn = false;
        }

        double overshootLimit = tankTarget + 0.2;
        const int MaxTrimAttempts = 3;
        for (int trim = 1; trim <= MaxTrimAttempts && state.CellPressure >= overshootLimit; trim++)
        {
            state.StatusText = $"{label} - Cell pressure {state.CellPressure:0.0}bar exceeds target, trimming via Vent ({trim}/{MaxTrimAttempts})";
            state.CellOn = false;
            state.VentOn = true;
            await Task.Delay(20, ct);
            state.VentOn = false;
            // 사용자 요청 : 밸브를 닫은 뒤 압력 확인은 2초 안정화 후에 한다.
            await Task.Delay(2000, ct);
            hw.RefreshPressuresNow();
        }
    }

    // 버그 대응 : state.H2On=false로 밸브를 닫아도 ARIO DO 신호 전송이 한 번 유실되면(재시도 없음)
    // 밸브가 실제로는 열린 채로 남아 Tank 압력이 목표를 훌쩍 넘겨 계속 오를 수 있다(사용자 보고 사례 :
    // 목표 5.2bar인데 실제로는 7~8bar까지 채워짐). 닫은 뒤 5초 동안 지켜보다 압력이 계속 오르면
    // (목표+0.1bar 초과) 닫기 명령을 다시 보낸다.
    private async Task CloseH2AndConfirmAsync(double target, CancellationToken ct)
    {
        var state = AppState.Instance;
        state.H2On = false;
        // 버그 수정 : state.H2On은 이미 false라 다시 대입해도 SetField가 "값이 안 바뀜"으로 보고
        // 실제 하드웨어 재전송(SetDigitalOutput)을 건너뛴다 - 재전송 자체가 무효화되어 있었다.
        // 소프트웨어 캐시(state.H2On)와 무관하게 매번 실제로 DO 신호를 다시 내보내도록
        // HardwareCommunicationService.SetDigitalOutput을 직접 호출한다.
        var hw = HardwareCommunicationService.Instance;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 5)
        {
            ct.ThrowIfCancellationRequested();
            if (state.TankPressure > target + 0.1) hw.SetDigitalOutput(ARIO.DO08N.MASK_P2, false);
            await Task.Delay(500, ct);
        }
    }

    // 사용자 요청 : Tank-Cell 압력 평형은 도달 후에도 최소 minHold 동안 유지되어야 하고, 2분 안에 도달하지
    // 못하면 타임아웃 알람을 띄운다. Dry->Wet 전환은 1분, 일반 블록의 Tank/Cell 압력 평형은 10초 -
    // 호출부에서 minHold로 구분한다.
    private async Task WaitForEqualizationHoldAsync(string expId, TimeSpan minHold, CancellationToken ct)
    {
        var state = AppState.Instance;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < minHold || Math.Abs(state.TankPressure - state.CellPressure) > 0.1)
        {
            ct.ThrowIfCancellationRequested();
            CheckSafetyConditions(expId, ct);
            if (sw.Elapsed.TotalMinutes >= 2)
            {
                HandleAlarm(expId, "N2_ERROR", "Tank-Cell pressure equalization timeout (over 2 min)", ct);
                sw.Restart();
            }
            await Task.Delay(500, ct);
        }
    }

    // 사용자 요청 : Cell 밸브를 채우고 닫은 뒤에도 Cell 압력이 block 압력+1bar를 넘으면, 측정 시작 전에
    // Vent 밸브를 100ms씩 열었다 닫았다(펄스)를 반복해 1bar 이하로 낮춘다(최종 보정). 30초 안에 못
    // 맞추면 알람을 띄운다(다른 안전조건과 동일하게 [예]로 계속/[아니오]로 중단 선택 가능).
    private async Task TrimCellPressureWithVentPulsesAsync(string expId, double limit, CancellationToken ct)
    {
        var state = AppState.Instance;
        var hw = HardwareCommunicationService.Instance;
        var sw = Stopwatch.StartNew();
        while (state.CellPressure > limit)
        {
            ct.ThrowIfCancellationRequested();
            CheckSafetyConditions(expId, ct);
            if (sw.Elapsed.TotalSeconds >= 30)
            {
                HandleAlarm(expId, "N2_ERROR", $"Cell pressure trim timeout (over 30s) - target below {limit:0.0}bar, current {state.CellPressure:0.0}bar", ct);
                sw.Restart();
            }
            state.VentOn = true;
            await Task.Delay(100, ct);
            state.VentOn = false;
            await Task.Delay(100, ct);
            hw.RefreshPressuresNow();
        }
    }

    // 사용자 요청 : "열평형 대기중 (600초)"가 고정 숫자로만 보여서 실제로 줄어들고 있는지 알 수 없었다 -
    // label을 주면 매초 남은 시간이 줄어드는 걸로 상태 텍스트를 갱신한다(label 없으면 기존처럼 조용히 대기만).
    private async Task DelayWithSafetyChecksAsync(string expId, int totalSec, CancellationToken ct, string? label = null)
    {
        var state = AppState.Instance;
        for (int elapsed = 0; elapsed < totalSec; elapsed++)
        {
            ct.ThrowIfCancellationRequested();
            CheckSafetyConditions(expId, ct);
            if (label != null) state.StatusText = $"{label} ({totalSec - elapsed}s)";
            await Task.Delay(1000, ct);
        }
    }

    // 압력감쇠 실측 : recipe.rcp Interval Time 간격으로 m_dCellP를 실제 시간에 맞춰 기록(시뮬레이션과 달리 압축하지 않음).
    // 사용자 요청 : recipe block 측정 도중(압력감쇠 실측 중) 정지하면 그때까지 모은 데이터라도 저장한다 -
    // 취소돼도 예외를 던지지 않고 지금까지 모은 t/p를 그대로 반환한다(취소 자체는 RunRealAsync가
    // ct.IsCancellationRequested로 다시 감지해 상위로 전파한다).
    // PressureTolerance를 반영한 stopPressure에 도달하면 기록을 멈춘다.
    private async Task<(List<double> t, List<double> p, List<double> temp1)> MeasureDecayRealAsync(string expId, AppState state, int intervalSec, double stopPressure, CancellationToken ct)
    {
        var t = new List<double>();
        var p = new List<double>();
        var temp1 = new List<double>();
        double elapsed = 0;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                CheckSafetyConditions(expId, ct);
                double pressure = state.CellPressure;
                t.Add(elapsed);
                p.Add(pressure);
                temp1.Add(state.PresentTemp);
                state.AddChartPoint(elapsed, pressure);
                // 이 구간에서는 펌프를 별도로 제어하지 않는다(직전 상태 그대로 유지 - Dry->Wet 전환
                // 후엔 정지 상태, 평소 경로면 동작 상태).
                if (pressure <= stopPressure) break;
                await Task.Delay(TimeSpan.FromSeconds(intervalSec), ct);
                elapsed += intervalSec;
            }
        }
        catch (OperationCanceledException)
        {
            // 부분 데이터라도 그대로 반환 - 취소 전파는 RunRealAsync 쪽에서 처리.
        }
        return (t, p, temp1);
    }

    // 사용자 요청 : 펌프 워터 체크 센서를 현재 물리적으로 빼놓은 상태라 DI03이 계속 "이상"으로 읽혀
    // 알람이 반복해서 뜬다 - 센서를 다시 연결할 때까지 이 검사만 임시로 비활성화한다(true로 되돌리면 복원).
    private const bool PumpWaterCheckEnabled = false;

    // sw.md "알람 처리" : Emg/Door/Pump water check/통신단절을 매 대기 루프마다 확인.
    private void CheckSafetyConditions(string expId, CancellationToken ct)
    {
        var state = AppState.Instance;
        if (state.Emg) HandleAlarm(expId, "EMG", "Emergency stop switch pressed.", ct);
        else if (state.Door) HandleAlarm(expId, "DOOR_OPEN", "Door is open.", ct);
        else if (PumpWaterCheckEnabled && !state.WaterOk) HandleAlarm(expId, "PUMP_WATER_CHECK", "Pump water check failed.", ct);
        else if (!HardwareCommunicationService.Instance.IsConnected) HandleAlarm(expId, "COMM_FAIL", "Hardware communication disconnected.", ct);
    }

    // sw.md "일시정지/비상정지 공통 안전동작" : temp_Stop/mot_Stop, LED 전환, 알람 로그, 이후 운영자 재개/중단 확인.
    // MessageBox.Show는 동기/블로킹 호출이지만 WPF는 모달 중에도 Dispatcher 메시지 펌프를 계속 처리하므로
    // 500ms 하드웨어 폴링(HardwareCommunicationService._timer)은 대기 중에도 계속 동작한다.
    private void HandleAlarm(string expId, string alarmType, string message, CancellationToken ct)
    {
        var hw = HardwareCommunicationService.Instance;
        var state = AppState.Instance;
        hw.TempStop();
        hw.PumpStop();
        state.IsTempRunning = false; // 사용자 요청 : 알람으로 정지된 동안 DT 화면 온도/펌프 토글도 실제 상태와 맞춘다.
        state.IsPumpRunning = false;
        state.IsCh1Running = false;
        state.FanOn = false;
        // LedStatus로 설정해야 R/G 원시채널 쓰기와 메인화면 3버튼 표시가 함께 갱신된다(RGB 조합: 경고=Yellow, 비상=Red).
        state.LedStatus = alarmType == "EMG" ? DtLedStatus.Red : DtLedStatus.Yellow;
        MeasurementRepository.InsertAlarm(expId, alarmType, message);
        state.StatusText = $"[ALARM] {message}";

        if (alarmType == "EMG")
            throw new OperationCanceledException("Work stopped by the emergency stop switch.");

        // WorkEngine은 MainViewModel.OnStartAsync가 캡처한 UI 스레드 SynchronizationContext 위에서
        // 실행되므로(다른 MessageBox.Show 호출들과 동일 패턴) 별도 Dispatcher.Invoke 없이 바로 호출한다.
        var answer = Views.CustomMessageBox.Show(
            $"{message}\n\nResolve the cause and press [Yes] to resume, or [No] to stop the work.",
            "Alarm", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        ct.ThrowIfCancellationRequested();
        if (answer != MessageBoxResult.Yes)
            throw new OperationCanceledException("User chose to stop the work after an alarm.");

        hw.TempRun();
        state.IsTempRunning = true; // 사용자 요청 : 재개 시 DT 화면 온도 토글도 실제 상태와 맞춘다.
        state.LedStatus = DtLedStatus.Green; // 작업 재개 -> working
    }

    // sw.md "일시정지/비상정지 공통 안전동작" 1~2번 + Work Stop : 온도/펌프 정지, 가스공급(N2/H2/Cell) 닫고 Vent 개방.
    // 사용자 요청 : 정지하기 전에 펌프를 10ml/M(고정값, DT 화면 설정값과 무관)으로 Dry 방향 1분 동작시켜
    // 습윤(wet) 경로에 남아있을 수 있는 액체를 정리한 뒤 멈춘다. 단, 이 1분을 기다리느라 정지 버튼을
    // 눌러도(또는 알람에서 "아니오"를 눌러도) 화면이 바로 반응하지 않는 문제가 있었다 - 이 퍼지는
    // RunPumpPurgeAsync로 분리해 백그라운드에서 수행하고, ApplySafetyStop 자체는 즉시 반환한다.
    // 사용자 보고 : Dry 블록에서 정지해도 펌프가 계속 도는 것처럼 보였다 - 이 퍼지는 Wet 경로에 남은
    // 액체를 씻어내기 위한 것이라 직전 블록이 Dry였다면 씻어낼 액체 자체가 없다. pumpWasWet이 false면
    // 퍼지를 돌리지 않고 펌프를 즉시 정지한다.
    private static void ApplySafetyStop(bool pumpWasWet)
    {
        var hw = HardwareCommunicationService.Instance;
        var state = AppState.Instance;
        // 사용자 요청 : 작업 중지 시 셋팅온도를 30도로 낮추고 히터(온도컨트롤러)를 끈다.
        // 사용자 보고 : 레시피 블록의 온도(예: 50도)가 정지 후에도 장치에 그대로 남아있던 사례 - RS-485가
        // 하필 이 순간 일시적으로 끊기면 SetTemp 쓰기 1회가 재시도 없이 조용히 유실될 수 있다. 안전정지의
        // 핵심 동작이라 짧은 간격으로 한 번 더 보내 유실 확률을 낮춘다.
        hw.SetTemp(30);
        Thread.Sleep(200);
        hw.SetTemp(30);
        state.SetTemp = 30;
        hw.TempStop(); // 사용자 요청 : 온도부터 먼저 끈다
        state.IsTempRunning = false;
        // 측정 중단/완료 시에는 냉각 Fan도 명시적으로 끈다.
        state.IsCh1Running = false;
        state.FanOn = false;
        if (pumpWasWet && !state.Emg)
        {
            _ = RunPumpPurgeAsync(hw);
        }
        else
        {
            hw.PumpStop();
            state.IsPumpRunning = false;
        }

        state.N2On = false;
        state.H2On = false;
        state.CellOn = false;
        state.VentOn = true;
    }

    // ApplySafetyStop이 즉시 반환할 수 있도록 분리한 백그라운드 펌프 퍼지. 이미 취소된 토큰과 무관하게
    // (인자로 토큰을 받지 않음) 항상 끝까지 수행한다 - 도중에 또 취소돼서 정리 동작이 씹히면 안 된다.
    private static async Task RunPumpPurgeAsync(HardwareCommunicationService hw)
    {
        AppState.Instance.IsPumpRunning = true; // 사용자 요청 : 종료 후 Dry 퍼지 동작 중에도 DT 화면 펌프 토글을 ON으로 표시.
        // 사용자 보고 : 퍼지가 돌 때도 있고 안 돌 때도 있다 - SetSpeed(DM420PR)가 모드전환/속도/RUN 3개
        // 레지스터를 순서대로 쓰는데, 중간에 RS-485 순간 오류로 하나만 유실돼도 이후 쓰기가 씹혀 펌프가
        // 안 돈다(TM2 SetTemp와 같은 유형의 문제). 짧은 간격으로 한 번 더 재전송해 유실 확률을 낮춘다.
        hw.SetPump(10, false);
        await Task.Delay(200);
        hw.SetPump(10, false);
        await Task.Delay(TimeSpan.FromMinutes(1));
        hw.PumpStop();
        AppState.Instance.IsPumpRunning = false;
    }

    private static async Task SimulatePurgeAsync(AppState state, RecipeData recipe, CancellationToken ct)
    {
        // process.pcs 질소 purging 시퀀스를 압축된 시간으로 표시만 함(실제 밸브 제어 없음).
        // 사용자 요청 : 반복 횟수는 recipe.PurgeCount(Fuzz Count)를 따른다.
        int purgeCount = Math.Max(1, recipe.PurgeCount);
        for (int i = 1; i <= purgeCount; i++)
        {
            state.StatusText = $"[Simulation] Nitrogen purging {i}/{purgeCount}";
            await Task.Delay(200, ct);
        }
    }

    private static async Task SimulateRampAsync(AppState state, bool isTemp, double target, CancellationToken ct)
    {
        double start = isTemp ? state.PresentTemp : state.CellPressure;
        const int steps = 8;
        for (int i = 1; i <= steps; i++)
        {
            ct.ThrowIfCancellationRequested();
            double v = start + (target - start) * i / steps;
            if (isTemp) state.PresentTemp = Math.Round(v, 1);
            else state.CellPressure = Math.Round(v, 2);
            await Task.Delay(60, ct);
        }
        if (isTemp) state.PresentTemp = target; else state.CellPressure = target;
    }

    private const int SlowPhaseSteps = 5;
    private const double FastPhaseFactor = 0.80; // 이후 급격히 0으로 수렴

    // 온도가 높을수록/Wet일수록 투과(누출)가 더 빠르다고 가정해 decay factor를 살짝 조정한다.
    // 같은 Cell Pressure 설정값이라도 블록마다(온도·Dry/Wet 조합) 곡선 모양이 달라지도록 해서,
    // cht_Main 누적 그래프에서 서로 다른 블록의 시뮬레이션 곡선이 완전히 겹쳐버리는 문제를 막는다.
    private static (double Slow, double Fast) GetDecayFactors(double setPressureBar, double pressureToleranceBar, int temperatureC, bool isWet)
    {
        double slowDrop = Math.Min(PressureTolerance.Normalize(pressureToleranceBar), setPressureBar * 0.5);
        double slow = setPressureBar > 0
            ? Math.Pow(Math.Max(0.01, 1.0 - slowDrop / setPressureBar), 1.0 / SlowPhaseSteps)
            : 0.97;
        double tempAdjust = (temperatureC - 30) * 0.0015;
        double wetAdjust = isWet ? 0.02 : 0.0;
        double fast = Math.Clamp(FastPhaseFactor - tempAdjust - wetAdjust, 0.55, 0.85);
        return (slow, fast);
    }

    // 감쇠 시뮬레이션이 몇 초 만에 끝날지 미리 계산 (그래프 x축을 처음부터 고정하기 위함)
    private static double EstimateDecayDurationSec(double setPressureBar, int intervalSec, int temperatureC, bool isWet, double pressureToleranceBar)
    {
        var (slowFactor, fastFactor) = GetDecayFactors(setPressureBar, pressureToleranceBar, temperatureC, isWet);
        double pressure = setPressureBar;
        int steps = 0;
        while (pressure > 0.05 && steps < 500)
        {
            pressure *= steps < SlowPhaseSteps ? slowFactor : fastFactor;
            steps++;
        }
        return (steps + 1) * intervalSec;
    }

    // 압력 감쇠(decay) 가상 데이터 생성: 설정된 허용범위 안의 샘플을 확보한 뒤 빠르게 0에 수렴한다.
    // 실제 센서의 0.1bar 양자화를 흉내내어 crossover.py 포팅 로직(plateau 중간점 축약)이 그대로 동작하도록 함.
    private static async Task<(List<double> t, List<double> p)> SimulateDecayAsync(
        AppState state, double setPressureBar, int intervalSec, int temperatureC, bool isWet, double pressureToleranceBar, CancellationToken ct)
    {
        var (slowFactor, fastFactor) = GetDecayFactors(setPressureBar, pressureToleranceBar, temperatureC, isWet);
        var t = new List<double>();
        var p = new List<double>();
        double pressure = setPressureBar;
        double elapsed = 0;
        int index = 0;

        while (pressure > 0.05)
        {
            ct.ThrowIfCancellationRequested();
            double quantized = Math.Round(pressure, 2); // 사용자 요청 : 측정값은 소수점 2째자리까지 계산
            t.Add(elapsed);
            p.Add(quantized);
            state.CellPressure = quantized;
            state.AddChartPoint(elapsed, quantized);
            await Task.Delay(20, ct);

            double factor = index < SlowPhaseSteps ? slowFactor : fastFactor;
            pressure *= factor;
            elapsed += intervalSec;
            index++;
        }
        // 종료점(0)까지 기록
        t.Add(elapsed);
        p.Add(0.0);
        state.CellPressure = 0.0;
        state.AddChartPoint(elapsed, 0.0);
        return (t, p);
    }
}
