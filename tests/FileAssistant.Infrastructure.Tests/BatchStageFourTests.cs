using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Core.Features.Organize;
using FileAssistant.Infrastructure.Engines;
using FileAssistant.Infrastructure.FileSystem;
using ImageMagick;

namespace FileAssistant.Infrastructure.Tests;

public sealed class BatchStageFourTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("filekite-batch-").FullName;

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task Paused_transfer_can_resume_or_cancel_before_atomic_commit(bool cancel, bool verify)
    {
        var source = Path.Combine(root, "原件 [1] 🌟.txt");
        var bytes = new byte[1024 * 1024];
        Random.Shared.NextBytes(bytes);
        File.WriteAllBytes(source, bytes);
        var destination = Path.Combine(root, "out");
        var service = new CopyService(Path.Combine(root, "history"));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var plan = await service.PlanAsync(new([source], destination) { VerifyHash = verify }, null, stop.Token);
        using var observer = new Observer();
        var running = service.ExecuteAsync(plan, observer, stop.Token);
        try
        {
            await observer.Waiting.Task.WaitAsync(stop.Token);
            Assert.False(running.IsCompleted);
            Assert.False(File.Exists(plan.Items.Single().Target));
            if (cancel) stop.Cancel();
        }
        finally { observer.Resume.Set(); }
        var report = await running;
        Assert.Equal(cancel, report.Cancelled);
        Assert.Empty(Directory.EnumerateFiles(destination, "*.tmp"));
        Assert.Equal(bytes, File.ReadAllBytes(source));
        if (cancel)
        {
            Assert.Empty(report.Outputs);
            Assert.Equal(CopyOutcome.Cancelled, Assert.Single(report.Items).Outcome);
        }
        else Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(report.Outputs).FullPath));
    }

    private sealed class Observer : ICopyProgress, IDisposable
    {
        private bool copying;
        public ManualResetEventSlim Resume { get; } = new(false);
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Report(ProcessingProgress value) => copying |= value.BytesCompleted > 0;
        public void WaitIfPaused(CancellationToken token)
        {
            if (!copying) return;
            Waiting.TrySetResult();
            Resume.Wait(token);
        }
        public void Dispose() => Resume.Dispose();
    }

    [Fact]
    public async Task Concurrent_cache_clears_and_renders_do_not_lose_render_permits()
    {
        var cache = Path.Combine(root, "cache");
        var service = new LocalFileProcessingService(new("ffmpeg.exe", cache));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var files = Enumerable.Range(0, 8).Select(i => Path.Combine(root, $"{i}.png")).ToArray();
        using var image = new MagickImage(MagickColors.Green, 240, 320);
        foreach (var file in files) image.Write(file);
        var renders = files.Select(path => service.PreviewAsync(path, 120, stop.Token)).ToArray();
        await Task.WhenAll(renders.Cast<Task>().Concat(Enumerable.Range(0, 8).Select(_ => service.ClearPreviewCacheAsync(stop.Token))));
        await service.ClearPreviewCacheAsync(stop.Token);
        Assert.Empty(Directory.GetFiles(cache, "*.png"));
        Assert.NotNull((await service.PreviewAsync(files[0], 120, stop.Token)).Png);
    }

    [Theory]
    [InlineData(5, "权限不足")]
    [InlineData(32, "占用")]
    [InlineData(33, "占用")]
    [InlineData(2, "不存在")]
    public void File_errors_explain_the_recovery_action(int code, string expected)
    {
        var error = new IOException("raw error", unchecked((int)0x80070000) | code);
        Assert.Contains(expected, FileCleanupEngine.Describe(error));
    }

    [Fact]
    public void Candidate_size_comes_from_the_reviewed_nodes_without_modifying_them()
    {
        File.WriteAllBytes(Path.Combine(root, "a.bin"), new byte[123]);
        File.WriteAllBytes(Path.Combine(root, "b.bin"), new byte[456]);
        var stamp = RegistryCleanup.Fingerprint(ResidueKind.Directory, root, null, default, out var bytes);
        Assert.Equal(579, bytes);
        Assert.Equal(stamp, RegistryCleanup.Fingerprint(ResidueKind.Directory, root, null, default));
        Assert.Equal(2, Directory.GetFiles(root).Length);
    }

    public void Dispose()
    {
        if (Path.GetDirectoryName(root) == Path.TrimEndingDirectorySeparator(Path.GetTempPath()) &&
            Path.GetFileName(root).StartsWith("filekite-batch-", StringComparison.Ordinal))
            Directory.Delete(root, true);
    }
}
