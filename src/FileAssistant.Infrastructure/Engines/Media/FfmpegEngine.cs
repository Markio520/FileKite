using FileAssistant.Core.Engines;

namespace FileAssistant.Infrastructure.Engines.Media;

internal sealed class FfmpegEngine(string executable)
{
    internal static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".mkv", ".avi", ".wmv", ".webm", ".m4v" };

    internal async Task PreviewAsync(string path, string output, int maximumEdge, CancellationToken token)
    {
        if (!File.Exists(executable)) throw new FileProcessingException("视频引擎尚未安装，请在引擎管理中检查组件。");
        const string failure = "无法提取视频首帧，格式可能不支持或文件已损坏。";
        await LocalEngineProcess.RunAsync(executable,
            ["-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file,pipe",
            "-i", path, "-map", "0:V:0", "-frames:v", "1", "-an", "-sn", "-vf",
            $"scale={maximumEdge}:{maximumEdge}:force_original_aspect_ratio=decrease", "-f", "image2", "-update", "1", output],
            TimeSpan.FromSeconds(25), token, failure, captureOutput: false);
        if (!File.Exists(output)) throw new FileProcessingException(failure);
    }
}
