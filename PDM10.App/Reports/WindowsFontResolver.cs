using System.IO;
using PdfSharp.Fonts;

namespace PDM10.App.Reports;

// PDFsharp 6.x의 UseWindowsFontsUnderWindows 자동 해석이 "Malgun Gothic"(한글 표시용)을 못 찾는 경우가 있어
// C:\Windows\Fonts의 실제 파일을 직접 읽어 반환하는 리졸버를 사용한다.
public class WindowsFontResolver : IFontResolver
{
    private const string Regular = "MalgunGothicRegular";
    private const string Bold = "MalgunGothicBold";
    private const string FontsDir = @"C:\Windows\Fonts";

    public byte[] GetFont(string faceName) => faceName == Bold
        ? File.ReadAllBytes(Path.Combine(FontsDir, "malgunbd.ttf"))
        : File.ReadAllBytes(Path.Combine(FontsDir, "malgun.ttf"));

    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
        new(isBold ? Bold : Regular, false, isItalic);
}
