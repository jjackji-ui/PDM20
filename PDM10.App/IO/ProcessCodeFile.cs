using System.IO;

namespace PDM10.App.IO;

// process.pcs / ready.pcs G코드 스타일 한 줄 : sw.md "process code" 절 명령 참고
// (DT/ST/PT/SPT/SPC/PTP/PCP/VN/VH/VC/VV/FR)
public record ProcessCodeLine(string Command, string Value, string Comment)
{
    public bool IsCommentOnly => Command.Length == 0;
}

public static class ProcessCodeFile
{
    public static List<ProcessCodeLine> Load(string path)
    {
        var result = new List<ProcessCodeLine>();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith(';'))
            {
                result.Add(new ProcessCodeLine("", "", line.TrimStart(';').Trim()));
                continue;
            }

            var semi = line.IndexOf(';');
            var code = (semi >= 0 ? line[..semi] : line).Trim();
            var comment = semi >= 0 ? line[(semi + 1)..].Trim() : "";

            var parts = code.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            var command = parts.Length > 0 ? parts[0] : "";
            var value = parts.Length > 1 ? parts[1].Trim() : "";
            result.Add(new ProcessCodeLine(command, value, comment));
        }
        return result;
    }
}
