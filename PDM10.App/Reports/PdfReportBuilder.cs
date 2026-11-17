using System.IO;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Shapes;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using PDM10.App.Calc;
using PDM10.App.Data;
using PDM10.App.IO;
using WpfColor = System.Windows.Media.Color;

namespace PDM10.App.Reports;

// report_1.pdf/report_2.pdf 공통 자동생성 템플릿 구조를 따른다(sw.md "PDF 리포트" 절).
// report_1.pdf의 5.1(Nafion 비교)은 비교 대상 기준 데이터가 없어 제외한다. 6절(안전성 검토)은
// report_1/2 양쪽에 모두 존재하므로 핵심 구성요소로 포함한다.
public record BlockSeries(int BlockNo, double TempC, List<double> TimeSec, List<double> PressureBar);

public static class PdfReportBuilder
{
    private const double FaradayConst = 96485.332; // C/mol
    private static readonly Color Navy = Color.FromRgb(0x1f, 0x3a, 0x5f);
    private static readonly Color Blue = Color.FromRgb(0x25, 0x63, 0xeb);
    private static readonly Color LightBlue = Color.FromRgb(0xe8, 0xf0, 0xfb);
    private static readonly Color Gray = Color.FromRgb(0x66, 0x66, 0x66);
    private static readonly Color Safe = Color.FromRgb(0xc6, 0xef, 0xce);
    private static readonly Color Caution = Color.FromRgb(0xff, 0xeb, 0x9c);
    private static readonly Color Danger = Color.FromRgb(0xff, 0xc7, 0xce);
    private static readonly WpfColor ChartBlue = WpfColor.FromRgb(0x25, 0x63, 0xeb);

    public static void Build(string pdfPath, ExperimentRecord exp, RecipeData recipe, List<ResultRow> results, List<BlockSeries> series, double pressureToleranceBar)
    {
        GlobalFontSettings.FontResolver ??= new WindowsFontResolver();
        string tempDir = Path.Combine(Path.GetTempPath(), "pdm10_pdf_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var blocks = recipe.Blocks;
            // 사용자 요청 : crossover 계산이 실패한 블록(ResultRow.ErrorMessage != null)은 그래프/통계/
            // 안전성 평가/종합의견처럼 숫자 계산에 쓰이는 곳에서는 제외해 0으로 왜곡되지 않게 하고,
            // 5절 데이터 표에서만 "Error"로 명시해 어느 블록이 빠졌는지 알 수 있게 한다.
            var validPairs = blocks.Zip(results, (b, r) => (Block: b, Result: r)).Where(p => p.Result.ErrorMessage == null).ToList();
            var validBlocks = validPairs.Select(p => p.Block).ToList();
            var validResults = validPairs.Select(p => p.Result).ToList();
            string reportNo = $"PMS-HC-{exp.RawFile}";
            var doc = new Document();
            doc.Info.Title = "H2 Crossover Report (from pdm10.db)";
            doc.Info.Author = "PERMEUS";
            SetupStyles(doc);

            var section = doc.AddSection();
            section.PageSetup.PageFormat = PageFormat.A4;
            section.PageSetup.TopMargin = "2cm";
            section.PageSetup.BottomMargin = "1.8cm";
            section.PageSetup.LeftMargin = "2cm";
            section.PageSetup.RightMargin = "2cm";

            AddHeaderFooter(section, reportNo);
            AddTitleBlock(section, reportNo, exp);
            AddSection1RequestInfo(section, exp);
            AddSection2SampleInfo(section, exp, recipe, validResults);
            AddSection3Principle(section);

            section.AddPageBreak();
            var tempsDistinct = blocks.Select(b => (double)b.Temperature).ToList();
            var fluxSeries = BuildResultSeries(validBlocks, validResults, r => r.FluxUmolM2S);
            var permeanceSeries = BuildResultSeries(validBlocks, validResults, r => r.PermeanceGpu);
            var permeabilitySeries = BuildResultSeries(validBlocks, validResults, r => r.PermeabilityBarrer);

            AddSectionHeading(section, "4. 측정 결과 — 그래프", "Results — Figures");
            AddFigure(section, tempDir, "fig1", "H2 Crossover Flux vs. Temperature", "Temperature (°C)", "H2 Flux (µmol s⁻¹ m⁻²)",
                fluxSeries, 1, "H2 crossover flux vs. temperature.");
            AddFigure(section, tempDir, "fig2", "H2 Permeance vs. Temperature", "Temperature (°C)", "H2 Permeance (GPU)",
                permeanceSeries, 2, "H2 permeance (GPU) vs. temperature.");

            section.AddPageBreak();
            AddFigure(section, tempDir, "fig3", "H2 Permeability vs. Temperature", "Temperature (°C)", "H2 Permeability (barrer)",
                permeabilitySeries, 3, "H2 permeability (barrer) vs. temperature.");
            AddDecayFigure(section, tempDir, series, blocks, exp, 4, pressureToleranceBar);
            AddSection5DataTable(section, exp, blocks, results);

            section.AddPageBreak();
            AddSection6Safety(section, tempDir, validBlocks, validResults);
            AddSection7Summary(section, exp, validBlocks, validResults);

            var renderer = new PdfDocumentRenderer { Document = doc };
            renderer.RenderDocument();
            renderer.PdfDocument.Save(pdfPath);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* 임시 폴더 정리 실패는 리포트 생성 성공 여부에 영향 없음 */ }
        }
    }

    private static void SetupStyles(Document doc)
    {
        var normal = doc.Styles["Normal"]!;
        normal.Font.Name = "Malgun Gothic";
        normal.Font.Size = 10;
        doc.Styles["Heading1"]!.Font.Size = 13;
        doc.Styles["Heading1"]!.Font.Bold = true;
        doc.Styles["Heading1"]!.Font.Color = Navy;
    }

    private static void AddHeaderFooter(Section section, string reportNo)
    {
        var header = section.Headers.Primary.AddParagraph();
        header.Format.Font.Bold = true;
        header.Format.Font.Color = Blue;
        header.Format.Font.Size = 11;
        header.AddText("PERMEUS");
        header.AddTab();
        header.Format.TabStops.AddTabStop("17cm", TabAlignment.Right);
        var run = header.AddFormattedText("수소 크로스오버 분석결과보고서", TextFormat.NotBold);
        run.Font.Color = Colors.Black;
        run.Font.Size = 9;
        var rule = section.Headers.Primary.AddParagraph();
        rule.Format.Borders.Bottom.Width = 1;
        rule.Format.Borders.Bottom.Color = Blue;
        rule.Format.SpaceAfter = "0.3cm";

        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = 8;
        footer.Format.Font.Color = Gray;
        footer.Format.Borders.Top.Width = 0.5;
        footer.Format.Borders.Top.Color = Color.FromRgb(0xcc, 0xcc, 0xcc);
        footer.AddText($"PERMEUS  |  대외비(Confidential)  |  {reportNo}");
        footer.AddTab();
        footer.Format.TabStops.AddTabStop("17cm", TabAlignment.Right);
        footer.AddPageField();
        footer.AddText(" / ");
        footer.AddNumPagesField();
    }

    private static void AddTitleBlock(Section section, string reportNo, ExperimentRecord exp)
    {
        var logo = section.AddParagraph();
        logo.Format.Alignment = ParagraphAlignment.Center;
        logo.Format.SpaceBefore = "0.3cm";
        var logoText = logo.AddFormattedText("PERMEUS");
        logoText.Font.Size = 26;
        logoText.Font.Bold = true;
        logoText.Font.Color = Blue;

        var tag = section.AddParagraph();
        tag.Format.Alignment = ParagraphAlignment.Center;
        tag.Format.SpaceAfter = "0.4cm";
        var tagText = tag.AddFormattedText("Secure Hydrogen Safety with us");
        tagText.Font.Italic = true;
        tagText.Font.Size = 10;
        tagText.Font.Color = Blue;

        var title = section.AddParagraph();
        title.Format.Alignment = ParagraphAlignment.Center;
        var titleText = title.AddFormattedText("수소 크로스오버 분석결과보고서");
        titleText.Font.Size = 19;
        titleText.Font.Bold = true;

        var sub = section.AddParagraph();
        sub.Format.Alignment = ParagraphAlignment.Center;
        sub.Format.SpaceAfter = "0.5cm";
        var subText = sub.AddFormattedText("Hydrogen Crossover Analysis Report");
        subText.Font.Italic = true;
        subText.Font.Size = 11;
        subText.Font.Color = Blue;

        var table = AddKeyValueTable(section,
            ("보고서 번호 / Report No.", reportNo, "발행일 / Issue Date", exp.ExpDate),
            ("버전 / Version", "1.0", "보안등급 / Confidentiality", "대외비 (Confidential)"),
            ("분석기관 / Issued by", "PERMEUS", "생성 / Generated", "자동 (from pdm10.db)"));
        table.Format.SpaceAfter = "0.4cm";
    }

    private static void AddSection1RequestInfo(Section section, ExperimentRecord exp)
    {
        AddSectionHeading(section, "1. 의뢰 정보", "Request Information");
        AddKeyValueTable(section,
            ("의뢰 기관\nRequesting Org.", exp.OrgName, "담당자 Contact", exp.Contact),
            ("측정일 Measured", exp.ExpDate, "보고일 Report Date", exp.ExpDate),
            ("분석 책임자 Analyst", $"PERMEUS {exp.Operator}", "Reviewed / Approved", "-"));
    }

    private static void AddSection2SampleInfo(Section section, ExperimentRecord exp, RecipeData recipe, List<ResultRow> results)
    {
        AddSectionHeading(section, "2. 분석 시료 정보 및 측정 조건", "Sample Information & Conditions");

        var temps = string.Join(" / ", recipe.Blocks.Select(b => b.Temperature).Distinct());
        var t1 = section.AddTable();
        t1.Borders.Width = 0.5;
        t1.Borders.Color = Color.FromRgb(0xcc, 0xcc, 0xcc);
        t1.AddColumn("1.2cm"); t1.AddColumn("5cm"); t1.AddColumn("4cm"); t1.AddColumn("5.8cm");
        var hr = t1.AddRow();
        hr.Shading.Color = Navy;
        hr.Format.Font.Color = Colors.White;
        hr.Format.Font.Bold = true;
        string[] heads = { "No.", "시료명 / Sample", "두께 / Thickness", "측정 온도 / Temperature" };
        for (int i = 0; i < heads.Length; i++) hr.Cells[i].AddParagraph(heads[i]);
        var dr = t1.AddRow();
        dr.Cells[0].AddParagraph("1");
        dr.Cells[1].AddParagraph(exp.MembraneName);
        dr.Cells[2].AddParagraph($"{exp.ThicknessUm:0.#####} µm");
        dr.Cells[3].AddParagraph($"{temps} ℃");
        t1.Format.SpaceAfter = "0.3cm";

        bool allWet = recipe.Blocks.All(b => b.IsWet);
        bool allDry = recipe.Blocks.All(b => !b.IsWet);
        string state = allWet ? "완전 수화 (Wet)" : allDry ? "건조 (Dry)" : "Dry/Wet 혼합";
        double dpMin = results.Count > 0 ? results.Min(r => r.DpBar) : 0;
        double dpMax = results.Count > 0 ? results.Max(r => r.DpBar) : 0;
        string dpText = Math.Abs(dpMax - dpMin) < 0.05 ? $"{dpMin:0.0} bar" : $"{dpMin:0.0} ~ {dpMax:0.0} bar";
        string eos = results.Count > 0 ? results[0].EosModel : "Fu-Shui H2 EOS";

        AddKeyValueTable(section,
            ("측정 방법 / Method", "압력감쇠법 (PDM)", "투과 가스 / Gas", "수소 (H2)"),
            ("차압 / ΔP", dpText, "막 상태 / State", state),
            ("비이상성 보정 / EOS", eos, "산출 / Reported", "Flux · Permeance · Permeability"));
    }

    private static void AddSection3Principle(Section section)
    {
        AddSectionHeading(section, "3. 측정 원리 및 방법", "Measurement Principle & Method");
        var p = section.AddParagraph();
        p.Format.SpaceAfter = "0.25cm";
        p.AddFormattedText("PERMEUS는 ").Font.Size = 10;
        var b1 = p.AddFormattedText("압력감쇠법(Pressure Decay Method, PDM)");
        b1.Bold = true;
        p.AddText("을 사용합니다. 부피·온도를 고정한 상태에서 수소가 막을 투과하며 발생하는 공급부 압력 감소를 시간에 따라 측정하고, 고압 수소 EOS로 몰수를 환산해 설정압력 윈도우에서 ");
        var b2 = p.AddFormattedText("moles–time 기울기로부터 flux를 산출");
        b2.Bold = true;
        p.AddText("합니다. 이후 Δp로 나누어 permeance(GPU), 두께를 곱해 permeability(barrer)를 계산합니다.");

        var box = section.AddTable();
        box.AddColumn("17cm");
        var row = box.AddRow();
        row.Shading.Color = Color.FromRgb(0xf2, 0xf2, 0xf2);
        var fp = row.Cells[0].AddParagraph();
        fp.Format.Alignment = ParagraphAlignment.Center;
        fp.Format.Font.Size = 10;
        fp.AddText("Flux = |dn/dt| / A     ·     Permeance = Flux / Δp     ·     Permeability = Permeance(GPU) × L (µm)");
        box.Format.SpaceAfter = "0.3cm";
    }

    private static List<ChartRenderer.ChartSeries> BuildResultSeries(List<RecipeBlockData> blocks, List<ResultRow> results, Func<ResultRow, double> pick)
    {
        var pts = new List<(double X, double Y)>();
        for (int i = 0; i < blocks.Count && i < results.Count; i++)
            pts.Add((blocks[i].Temperature, pick(results[i])));
        return new List<ChartRenderer.ChartSeries> { new("", ChartBlue, pts, ShowValueLabels: true) };
    }

    private static void AddFigure(Section section, string tempDir, string fileKey, string title, string xLabel, string yLabel,
        List<ChartRenderer.ChartSeries> series, int figNo, string captionEn)
    {
        byte[] png = ChartRenderer.RenderLineChart(title, xLabel, yLabel, series);
        string path = Path.Combine(tempDir, fileKey + ".png");
        File.WriteAllBytes(path, png);
        var img = section.AddImage(path);
        img.Width = "15cm";
        img.LockAspectRatio = true;
        img.Left = MigraDoc.DocumentObjectModel.Shapes.ShapePosition.Center;

        var cap = section.AddParagraph();
        cap.Format.Alignment = ParagraphAlignment.Center;
        cap.Format.SpaceAfter = "0.3cm";
        var capText = cap.AddFormattedText($"Figure {figNo}. {captionEn}");
        capText.Font.Italic = true;
        capText.Font.Size = 8.5;
        capText.Font.Color = Gray;
    }

    private static void AddDecayFigure(Section section, string tempDir, List<BlockSeries> series, List<RecipeBlockData> blocks, ExperimentRecord exp, int figNo, double pressureToleranceBar)
    {
        var chartSeries = new List<ChartRenderer.ChartSeries>();
        var palette = new[] { WpfColor.FromRgb(0x25, 0x63, 0xeb), WpfColor.FromRgb(0x22, 0x8b, 0x22), WpfColor.FromRgb(0xe6, 0x8a, 0x00), WpfColor.FromRgb(0xb0, 0x30, 0x60) };
        for (int i = 0; i < series.Count; i++)
        {
            var s = series[i];
            var pts = s.TimeSec.Zip(s.PressureBar, (t, p) => (t / 3600.0, p)).ToList();
            chartSeries.Add(new ChartRenderer.ChartSeries($"{s.TempC:0} ℃", palette[i % palette.Length], pts, ShowMarkers: false));
        }
        List<ChartRenderer.HBand>? bands = null;
        if (blocks.Count > 0)
        {
            double lo = PressureTolerance.WindowAround(blocks.Min(b => b.Pressure), pressureToleranceBar).LowBar;
            double hi = PressureTolerance.WindowAround(blocks.Max(b => b.Pressure), pressureToleranceBar).HighBar;
            bands = new List<ChartRenderer.HBand> { new(lo, hi, WpfColor.FromRgb(0xaa, 0xaa, 0xaa)) };
        }
        byte[] png = ChartRenderer.RenderLineChart($"Pressure Decay Curves ({exp.MembraneName})", "Time (h)", "Pressure (bar, gauge)",
            chartSeries, bands: bands);
        string path = Path.Combine(tempDir, "fig_decay.png");
        File.WriteAllBytes(path, png);
        var img = section.AddImage(path);
        img.Width = "15cm";
        img.LockAspectRatio = true;
        img.Left = MigraDoc.DocumentObjectModel.Shapes.ShapePosition.Center;

        var cap = section.AddParagraph();
        cap.Format.Alignment = ParagraphAlignment.Center;
        cap.Format.SpaceAfter = "0.3cm";
        var capText = cap.AddFormattedText($"Figure {figNo}. Pressure decay curves (raw data, read from pdm10.db).");
        capText.Font.Italic = true;
        capText.Font.Size = 8.5;
        capText.Font.Color = Gray;
    }

    private static void AddSection5DataTable(Section section, ExperimentRecord exp, List<RecipeBlockData> blocks, List<ResultRow> results)
    {
        AddSectionHeading(section, "5. 측정 결과 — 데이터 표", "Results — Data Table");
        var t = section.AddTable();
        t.Borders.Width = 0.5;
        t.Borders.Color = Color.FromRgb(0xcc, 0xcc, 0xcc);
        for (int i = 0; i < 5; i++) t.AddColumn("3.4cm");
        var hr = t.AddRow();
        hr.Shading.Color = Navy;
        hr.Format.Font.Color = Colors.White;
        hr.Format.Font.Bold = true;
        hr.Format.Alignment = ParagraphAlignment.Center;
        string[] heads = { "온도 / T (℃)", "두께 / l (µm)", "Flux (µmol/(m²·s))", "Permeance (GPU)", "Permeability (barrer)" };
        for (int i = 0; i < heads.Length; i++) hr.Cells[i].AddParagraph(heads[i]);

        // 사용자 요청 : crossover 계산이 실패한 블록은 값 대신 "Error"를 표시하고, 사유는 표 아래
        // 각주로 모아 보여준다(실험을 중단하지 않고 다음 블록으로 계속 진행했으므로).
        var failedRows = new List<(int TempC, string Message)>();
        for (int i = 0; i < blocks.Count && i < results.Count; i++)
        {
            var row = t.AddRow();
            row.Format.Alignment = ParagraphAlignment.Center;
            if (i % 2 == 1) row.Shading.Color = Color.FromRgb(0xf5, 0xf8, 0xfc);
            row.Cells[0].AddParagraph(blocks[i].Temperature.ToString());
            row.Cells[1].AddParagraph(exp.ThicknessUm.ToString("0.#####"));
            if (results[i].ErrorMessage != null)
            {
                row.Cells[2].AddParagraph("Error");
                row.Cells[3].AddParagraph("Error");
                row.Cells[4].AddParagraph("Error");
                row.Cells[2].Shading.Color = Danger;
                row.Cells[3].Shading.Color = Danger;
                row.Cells[4].Shading.Color = Danger;
                failedRows.Add((blocks[i].Temperature, results[i].ErrorMessage!));
            }
            else
            {
                row.Cells[2].AddParagraph(results[i].FluxUmolM2S.ToString("0.00"));
                row.Cells[3].AddParagraph(results[i].PermeanceGpu.ToString("0.000"));
                row.Cells[4].AddParagraph(results[i].PermeabilityBarrer.ToString("0.00"));
            }
        }
        var note = section.AddParagraph();
        note.Format.Font.Size = 8;
        note.Format.Font.Color = Gray;
        note.Format.SpaceBefore = "0.15cm";
        note.Format.SpaceAfter = "0.3cm";
        note.AddText($"• {exp.MembraneName}, 단일 측정값(n=1).  • Permeance(GPU) = Permeability(barrer) / 두께(µm).");
        if (failedRows.Count > 0)
        {
            var errNote = section.AddParagraph();
            errNote.Format.Font.Size = 8;
            errNote.Format.Font.Color = Color.FromRgb(0xb0, 0x30, 0x30);
            errNote.Format.SpaceAfter = "0.3cm";
            errNote.AddText("• Error: " + string.Join("  ", failedRows.Select(f => $"{f.TempC}℃ - {f.Message}")) +
                " (해당 조건은 계산 실패로 제외되었으며 그래프·안전성 평가·종합의견에는 반영되지 않았습니다.)");
        }
    }

    private static void AddSection6Safety(Section section, string tempDir, List<RecipeBlockData> blocks, List<ResultRow> results)
    {
        AddSectionHeading(section, "6. 안전성 검토", "Safety Inspection — Anode H2");
        var p = section.AddParagraph();
        p.Format.SpaceAfter = "0.2cm";
        p.AddText("측정 flux로부터 양극(anode) O2 측 수소농도를 전류밀도별로 추정합니다 (flux 기반). 기준: LFL 4 vol%, 운전한계 2 vol%(50% LFL).");

        double[] iCols = { 0.2, 1.0, 2.0 };
        var t = section.AddTable();
        t.Borders.Width = 0.5;
        t.Borders.Color = Color.FromRgb(0xcc, 0xcc, 0xcc);
        t.AddColumn("2.6cm");
        foreach (var _ in iCols) t.AddColumn("3.6cm");
        t.AddColumn("4cm");
        var hr = t.AddRow();
        hr.Shading.Color = Navy;
        hr.Format.Font.Color = Colors.White;
        hr.Format.Font.Bold = true;
        hr.Format.Alignment = ParagraphAlignment.Center;
        hr.Cells[0].AddParagraph("온도 (℃)");
        for (int i = 0; i < iCols.Length; i++) hr.Cells[i + 1].AddParagraph($"xH2 @{iCols[i]:0.0} A/cm²");
        hr.Cells[iCols.Length + 1].AddParagraph("2 vol% 도달 i (A/cm²)");

        var xh2Series = new List<ChartRenderer.ChartSeries>();
        var palette = new[] { WpfColor.FromRgb(0x25, 0x63, 0xeb), WpfColor.FromRgb(0x22, 0x8b, 0x22), WpfColor.FromRgb(0xe6, 0x8a, 0x00), WpfColor.FromRgb(0xb0, 0x30, 0x60) };
        bool anyLfl = false;

        for (int i = 0; i < blocks.Count && i < results.Count; i++)
        {
            double jSi = results[i].FluxUmolM2S * 1e-10; // mol/(s*cm^2)
            var row = t.AddRow();
            row.Format.Alignment = ParagraphAlignment.Center;
            row.Cells[0].AddParagraph(blocks[i].Temperature.ToString());
            for (int c = 0; c < iCols.Length; c++)
            {
                double xh2 = XH2Percent(jSi, iCols[c]);
                row.Cells[c + 1].AddParagraph(xh2.ToString("0.00"));
                row.Cells[c + 1].Shading.Color = xh2 >= 4 ? Danger : xh2 >= 2 ? Caution : Safe;
                if (iCols[c] <= 0.21 && xh2 >= 4) anyLfl = true;
            }
            double i2 = 4 * FaradayConst * jSi * (100.0 / 2.0 - 1.0);
            row.Cells[iCols.Length + 1].AddParagraph($"≥ {i2:0.00}");

            var curve = new List<(double, double)>();
            for (int k = 1; k <= 80; k++)
            {
                double iVal = 2.0 * k / 80;
                curve.Add((iVal, XH2Percent(jSi, iVal)));
            }
            xh2Series.Add(new ChartRenderer.ChartSeries($"{blocks[i].Temperature} ℃", palette[i % palette.Length], curve, ShowMarkers: false));
        }

        var legend = section.AddParagraph();
        legend.Format.Font.Size = 8;
        legend.Format.Font.Color = Gray;
        legend.Format.SpaceBefore = "0.1cm";
        legend.AddText("< 2 vol% (안전)   •   2–4 vol% (주의)   •   ≥ 4 vol% (LFL 초과)");
        legend.Format.SpaceAfter = "0.3cm";

        // 버그 수정 : 정지 시점까지 완료된 결과가 하나도 없으면(results가 비어 xh2Series도 비어있음)
        // .Max()가 "Sequence contains no elements"로 죽는다 - 이 경우 기본 배율(5)만 쓴다.
        var xh2Points = xh2Series.SelectMany(s => s.Points).ToList();
        byte[] png = ChartRenderer.RenderLineChart("Estimated Anode H2 Concentration", "Current density (A cm⁻²)", "H2 in anode O2 (vol%)",
            xh2Series, yMax: Math.Max(5, xh2Points.Count > 0 ? xh2Points.Max(pt => pt.Y) * 1.1 : 0),
            hLines: new List<ChartRenderer.HLine> { new(4, WpfColor.FromRgb(0xcc, 0x00, 0x00), "LFL = 4%"), new(2, WpfColor.FromRgb(0xcc, 0x66, 0x00), "Safety limit = 2% (50% LFL)") });
        string path = Path.Combine(tempDir, "fig5.png");
        File.WriteAllBytes(path, png);
        var img = section.AddImage(path);
        img.Width = "15cm";
        img.LockAspectRatio = true;
        img.Left = MigraDoc.DocumentObjectModel.Shapes.ShapePosition.Center;
        var cap = section.AddParagraph();
        cap.Format.Alignment = ParagraphAlignment.Center;
        var capText = cap.AddFormattedText("Figure 5. Estimated anode H2-in-O2 vs. current density.");
        capText.Font.Italic = true;
        capText.Font.Size = 8.5;
        capText.Font.Color = Gray;

        if (anyLfl)
        {
            var warn = section.AddParagraph();
            warn.Format.Font.Bold = true;
            warn.Format.Font.Color = Color.FromRgb(0xcc, 0x00, 0x00);
            warn.Format.SpaceBefore = "0.2cm";
            warn.AddText("• 저전류(0.2 A/cm²) 구간에서 LFL(4 vol%)을 초과하는 온도 조건이 있어 저전류 기동·정지 시 주의가 필요합니다.");
        }
        var box = section.AddTable();
        box.AddColumn("17cm");
        var brow = box.AddRow();
        brow.Shading.Color = Color.FromRgb(0xf2, 0xf2, 0xf2);
        var bp = brow.Cells[0].AddParagraph();
        bp.Format.Font.Size = 8.5;
        var bBold = bp.AddFormattedText("가정 / Assumptions: ");
        bBold.Bold = true;
        bp.AddText("측정 차압에서 측정된 flux가 운전 차압에서도 유지된다고 가정한 참고용 추정치입니다. 운전 압력이 다르면 flux를 차압에 비례해 보정하십시오.");
        box.Format.SpaceAfter = "0.3cm";
    }

    private static double XH2Percent(double jSiMolPerSCm2, double currentDensityAcm2)
    {
        double o2Rate = currentDensityAcm2 / (4 * FaradayConst);
        if (jSiMolPerSCm2 + o2Rate <= 0) return 0;
        return jSiMolPerSCm2 / (jSiMolPerSCm2 + o2Rate) * 100.0;
    }

    private static void AddSection7Summary(Section section, ExperimentRecord exp, List<RecipeBlockData> blocks, List<ResultRow> results)
    {
        AddSectionHeading(section, "7. 종합 의견 및 서명", "Summary & Sign-off");
        var p = section.AddParagraph();
        p.Format.SpaceAfter = "0.3cm";
        if (blocks.Count > 0 && results.Count > 0)
        {
            var first = blocks[0]; var last = blocks[^1];
            var rFirst = results[0]; var rLast = results[^1];
            string trend = rLast.FluxUmolM2S >= rFirst.FluxUmolM2S ? "증가" : "감소";
            // 버그 수정 : 측정을 중간에 정지하면 results.Count < blocks.Count일 수 있어(사용자 요청 :
            // 정지 시점까지의 부분 데이터 저장), blocks.Count까지만 돌면 범위를 벗어난다.
            bool anyLfl = Enumerable.Range(0, Math.Min(blocks.Count, results.Count)).Any(i => XH2Percent(results[i].FluxUmolM2S * 1e-10, 0.2) >= 4);
            string safetyNote = anyLfl
                ? "저전류·고온 구간에서 LFL을 초과할 수 있어 운전 전류밀도 관리가 필요합니다."
                : "평가 범위에서 LFL 미도달로 안전성은 양호합니다.";
            p.AddText($"{exp.OrgName} 의뢰 {exp.MembraneName} 시료는 온도 변화에 따라 수소 크로스오버가 {trend}하였으며({first.Temperature}→{last.Temperature} ℃에서 flux {rFirst.FluxUmolM2S:0.0}→{rLast.FluxUmolM2S:0.0} µmol/(m²·s), permeability {rFirst.PermeabilityBarrer:0.0}→{rLast.PermeabilityBarrer:0.0} barrer), {safetyNote} 상세 수치는 5절, 안전성 평가는 6절을 참조하십시오.");
        }

        var t = section.AddTable();
        t.Borders.Width = 0.5;
        t.Borders.Color = Color.FromRgb(0xcc, 0xcc, 0xcc);
        t.AddColumn("5.6cm"); t.AddColumn("5.6cm"); t.AddColumn("5.6cm");
        var hr = t.AddRow();
        hr.Shading.Color = Navy;
        hr.Format.Font.Color = Colors.White;
        hr.Format.Font.Bold = true;
        hr.Cells[0].AddParagraph("분석자 / Analyst");
        hr.Cells[1].AddParagraph("검토자 / Reviewer");
        hr.Cells[2].AddParagraph("승인자 / Approver");
        var vr = t.AddRow();
        vr.Height = "1.6cm";
        vr.Cells[0].AddParagraph($"PERMEUS {exp.Operator}\n{exp.ExpDate}");
        vr.Cells[1].AddParagraph("-");
        vr.Cells[2].AddParagraph("-");
        t.Format.SpaceAfter = "0.3cm";

        var contact = section.AddParagraph();
        var cb = contact.AddFormattedText("문의 / Contact: ");
        cb.Bold = true;
        var ci = contact.AddFormattedText("PERMEUS — Secure Hydrogen Safety with us");
        ci.Italic = true;
    }

    private static void AddSectionHeading(Section section, string ko, string en)
    {
        var h = section.AddParagraph();
        h.Format.SpaceBefore = "0.3cm";
        h.Format.SpaceAfter = "0.15cm";
        h.Format.Borders.Bottom.Width = 1.2;
        h.Format.Borders.Bottom.Color = Blue;
        var hko = h.AddFormattedText(ko);
        hko.Bold = true;
        hko.Size = 13;
        hko.Color = Navy;
        h.AddText("  ");
        var hen = h.AddFormattedText(en);
        hen.Italic = true;
        hen.Size = 9;
        hen.Color = Gray;
    }

    private static Table AddKeyValueTable(Section section, params (string Label1, string Value1, string Label2, string Value2)[] rows)
    {
        var t = section.AddTable();
        t.Borders.Width = 0.5;
        t.Borders.Color = Color.FromRgb(0xcc, 0xcc, 0xcc);
        t.AddColumn("4cm"); t.AddColumn("4.5cm"); t.AddColumn("4cm"); t.AddColumn("4.5cm");
        foreach (var (l1, v1, l2, v2) in rows)
        {
            var r = t.AddRow();
            r.Cells[0].Shading.Color = LightBlue;
            r.Cells[0].Format.Font.Bold = true;
            r.Cells[0].AddParagraph(l1);
            r.Cells[1].AddParagraph(v1);
            r.Cells[2].Shading.Color = LightBlue;
            r.Cells[2].Format.Font.Bold = true;
            r.Cells[2].AddParagraph(l2);
            r.Cells[3].AddParagraph(v2);
        }
        return t;
    }
}
