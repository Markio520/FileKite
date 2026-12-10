using System.Text.Json;
using FileAssistant.McpServer;

namespace FileAssistant.McpServer.Tests;

public sealed class ToolServiceTests
{
    private sealed class UnusedWindow : IWorkbenchWindow
    {
        public bool IsOpen => false;
        public Task ShowAsync(object initial, Action opening, CancellationToken token = default) => throw new InvalidOperationException();
        public void Dispose() { }
    }

    [Fact]
    public async Task SlowEvidenceDoesNotBlockVolumeSearchWindowOrBasicEvidence()
    {
        var profile = WorkbenchProfile.Resolve(Path.Combine(Path.GetTempPath(), "FileKite-test-" + Guid.NewGuid().ToString("N")));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var service = new ToolService(profile, (_, token, detail) =>
        {
            if (detail != InspectionDetails.Basic)
            {
                entered.TrySetResult();
                release.Wait(token);
            }
            return new { items = Array.Empty<object>() };
        });
        using var session = new WindowSession("test", service, (_, _, _) => new UnusedWindow());
        var paths = new[] { AppContext.BaseDirectory };
        var full = service.CallLocalAsync("filekite_inspect_path", JsonSerializer.SerializeToElement(new { paths, detail = "full" }), timeout.Token);
        try
        {
            await entered.Task.WaitAsync(timeout.Token);
            var results = await Task.WhenAll(
                service.CallLocalAsync("filekite_list_volumes", JsonSerializer.SerializeToElement(new { }), timeout.Token),
                service.CallLocalAsync("filekite_search", JsonSerializer.SerializeToElement(new { query = "fixture" }), timeout.Token),
                service.CallLocalAsync("filekite_inspect_path", JsonSerializer.SerializeToElement(new { paths }), timeout.Token),
                service.InitialAsync(new("batch", "rename", null, "", "embedded"), session, null, timeout.Token)).WaitAsync(timeout.Token);
            Assert.Equal(4, results.Length);
            Assert.False(full.IsCompleted);
        }
        finally
        {
            release.Set();
            await full;
        }
    }

    [Fact]
    public async Task BasicEvidenceReportsWhichDetailsWereSkippedAndDirectorySummaryCanBeRequested()
    {
        var profile = WorkbenchProfile.Resolve(Path.Combine(Path.GetTempPath(), "FileKite-test-" + Guid.NewGuid().ToString("N")));
        var service = new ToolService(profile);
        var directory = Directory.CreateTempSubdirectory("FileKite-inspection-");
        var sample = Path.Combine(directory.FullName, "sample.txt");
        var paths = new[] { directory.FullName };
        async Task<JsonElement> Inspect(string detail)
        {
            var result = await service.CallLocalAsync("filekite_inspect_path", JsonSerializer.SerializeToElement(new { paths, detail }), default);
            return JsonSerializer.SerializeToElement(result, McpSession.Json).GetProperty("structuredContent").GetProperty("items")[0];
        }
        try
        {
            await File.WriteAllTextAsync(sample, "fixture");
            var basic = await Inspect("basic");
            Assert.Equal("directory", basic.GetProperty("kind").GetString());
            Assert.True(basic.GetProperty("partial").GetBoolean());
            Assert.False(basic.GetProperty("directorySummaryChecked").GetBoolean());
            Assert.False(basic.GetProperty("ownershipChecked").GetBoolean());
            Assert.False(basic.GetProperty("locksChecked").GetBoolean());
            Assert.Equal(JsonValueKind.Null, basic.GetProperty("allocatedBytes").ValueKind);
            var summary = await Inspect("directory");
            Assert.True(summary.GetProperty("directorySummaryChecked").GetBoolean());
            Assert.False(summary.GetProperty("ownershipChecked").GetBoolean());
            Assert.False(summary.GetProperty("locksChecked").GetBoolean());
            Assert.Equal(1, summary.GetProperty("fileCount").GetInt32());
        }
        finally
        {
            File.Delete(sample);
            directory.Delete();
        }
    }
}
