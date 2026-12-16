using FileAssistant.App.Features.Search;
using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;

namespace FileAssistant.App.Tests;

public sealed class SearchExperienceTests
{
    [Fact]
    public async Task Refresh_and_navigation_keep_valid_rows_but_reject_stale_multi_selection()
    {
        var vm = new SearchViewModel(new Pages(), () => [], TestImports.None);
        vm.Activate();
        var rows = vm.Results.Take(50).ToArray();
        vm.SelectedItem = rows[0];
        vm.SelectionCount = 1;
        vm.Deactivate();
        vm.Activate();
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.IsCurrentSelection(rows));
        Assert.Same(rows[0], vm.SelectedItem);
        vm.FilePathsChanged(removed: [rows[20].FullPath]);
        Assert.False(vm.IsCurrentSelection(rows));
        Assert.Same(rows[0], vm.SelectedItem);
        vm.Deactivate();
    }

    [Fact]
    public async Task ScrollingBothWaysRetainsOnlyTheWindowAndExplicitSelections()
    {
        var service = new Pages();
        var vm = new SearchViewModel(service, () => [], TestImports.None);
        vm.Activate();
        var first = vm.Results[0];
        vm.SelectedItem = first;
        vm.SelectionCount = 1;
        while (vm.CanLoadMore)
        {
            await vm.LoadMoreCommand.ExecuteAsync(null);
            Assert.InRange(vm.Results.Count, 1, SearchViewModel.WindowSize + 1);
            Assert.Same(first, vm.SelectedItem);
            Assert.Equal(vm.Results.Count, vm.Results.Select(r => r.FullPath).Distinct().Count());
        }
        Assert.Equal("2399.txt", vm.Results[^1].Name);
        Assert.True(vm.CanLoadPrevious);
        while (vm.CanLoadPrevious) await vm.LoadPreviousCommand.ExecuteAsync(null);
        Assert.Equal(SearchViewModel.WindowSize, vm.Results.Count);
        Assert.Same(first, vm.Results[0]);
        Assert.Equal("0999.txt", vm.Results[^1].Name);
        Assert.True(vm.CanLoadMore);
        vm.Deactivate();
    }

    [Fact]
    public async Task PartialLastPageScrollsBackWithoutDuplicatesOrLostRows()
    {
        var service = new Pages { Count = 1001 };
        var vm = new SearchViewModel(service, () => [], TestImports.None);
        vm.Activate();
        while (vm.CanLoadMore) await vm.LoadMoreCommand.ExecuteAsync(null);
        Assert.Equal("0001.txt", vm.Results[0].Name);
        await vm.LoadPreviousCommand.ExecuteAsync(null);
        Assert.Equal(1000, vm.Results.Count);
        Assert.Equal("0999.txt", vm.Results[^1].Name);
        Assert.False(vm.CanLoadPrevious);
        vm.Deactivate();
    }

    [Fact]
    public async Task GenerationChangeDuringDeepPagingRereadsOnlyTheResidentWindow()
    {
        var service = new Pages();
        var vm = new SearchViewModel(service, () => [], TestImports.None);
        vm.Activate();
        for (var i = 0; i < 7; i++) await vm.LoadMoreCommand.ExecuteAsync(null);
        service.Generation = "updated";
        await vm.LoadMoreCommand.ExecuteAsync(null);
        Assert.Equal(800, service.Last!.Offset);
        Assert.Equal(SearchViewModel.WindowSize, service.Last.PageSize);
        Assert.Equal("0800.txt", vm.Results[0].Name);
        Assert.Equal("1799.txt", vm.Results[^1].Name);
        vm.Deactivate();
    }

    [Theory]
    [InlineData(135, 95, 1.5, 256)]
    [InlineData(0, 0, 1, 300)]
    [InlineData(1500, 900, 2, 2048)]
    [InlineData(90, 400, 1, 448)]
    public void PreviewDecodeBudgetUsesDpiAndStableSizeBuckets(double width, double height, double scale, int expected) =>
        Assert.Equal(expected, FileAssistant.App.Features.Preview.PngImageSizing.DisplayEdge(width, height, scale, 300));

    private sealed class Pages : IFileSearch
    {
        public string Generation = "first";
        public int Count = 2400;
        public SearchRequest? Last;
        public Task<SearchPage> SearchAsync(SearchRequest request, IReadOnlyList<SearchFile> batch, IProgress<SearchProgress>? progress, CancellationToken token)
        {
            Last = request;
            var rows = Enumerable.Range(request.Offset, Math.Min(request.PageSize, Count - request.Offset))
                .Select(i => new SearchFile($@"D:\{i:0000}.txt", false, i, null)).ToArray();
            return Task.FromResult(new SearchPage(rows, Count, "test") { IndexGeneration = Generation });
        }
        public void InvalidateFolder() { }
    }

    private sealed class NavigationReader : IDirectoryContentReader
    {
        public Task<IReadOnlyList<SearchFile>> ReadAsync(string path, CancellationToken token) => Task.FromResult<IReadOnlyList<SearchFile>>(
            [new(Path.Join(path, ".git"), true, null, null), new(Path.Join(path, "hidden"), true, null, null) { IsHiddenOrSystem = true },
                new(Path.Join(path, "visible"), true, null, null)]);
    }

    [Fact]
    public async Task FolderNavigationHonorsVisibilityAndExcludeSettingsAsTheyChange()
    {
        var settings = new AppSettings { ShowHidden = false, ExcludedDirectories = [".git"] };
        var model = new SearchViewModel(new RecordingSearch(), () => [], TestImports.None,
            directoryReader: new NavigationReader(), preferences: () => settings);
        Assert.Equal("visible", Assert.Single(await model.ReadLocationFoldersAsync(@"D:\root", default)).Name);
        settings = settings with { ShowHidden = true, ExcludedDirectories = [] };
        model.ApplyPreferences();
        Assert.Equal(1, model.LocationVisibilityRevision);
        Assert.Equal(3, (await model.ReadLocationFoldersAsync(@"D:\root", default)).Count);
    }

    [Fact]
    public void ExternalRenameUpdatesTheSelectedSearchRowAndRemovalClearsItsDetail()
    {
        var model = new SearchViewModel(new RecordingSearch(), () => [], TestImports.None);
        model.Activate();
        var row = Assert.Single(model.Results);
        model.SelectedItem = row; model.SelectionCount = 1;
        model.FilePathsChanged([new(row.FullPath, @"D:\second.txt", false)]);
        Assert.Same(row, Assert.Single(model.Results));
        Assert.Same(row, model.SelectedItem);
        Assert.Equal(@"D:\second.txt", model.DetailPath);
        model.FilePathsChanged(removed: [row.FullPath]);
        Assert.Empty(model.Results); Assert.Null(model.SelectedItem); Assert.Equal(0, model.SelectionCount);
        model.Deactivate();
    }

    [Fact]
    public async Task Rapid_text_and_filter_changes_issue_only_the_final_debounced_query()
    {
        var search = new RecordingSearch();
        var vm = new SearchViewModel(search, () => [], TestImports.None);
        vm.Activate();
        vm.QueryText = "p"; vm.QueryText = "pr"; vm.QueryText = "产品";
        vm.KindIndex = (int)SearchKind.Images; vm.SortBy(SearchSort.Size); vm.SortBy(SearchSort.Size);
        Assert.Equal(1, search.Calls);
        await Settled(vm);
        Assert.Equal(2, search.Calls);
        Assert.Equal("产品", search.Last!.Text);
        Assert.Equal(SearchKind.Images, search.Last.Kind);
        Assert.Equal(SearchSort.Size, search.Last.Sort);
        Assert.True(search.Last.Descending);
        Assert.Empty(vm.NameSortGlyph);
        Assert.NotEmpty(vm.SizeSortGlyph);
        Assert.Contains("当前降序", vm.SizeSortDescription);
        vm.Deactivate();
    }

    [Fact]
    public async Task Native_input_dispatch_coalesces_one_turn_and_keeps_ime_composition_unpublished()
    {
        var queue = new InputTurn();
        var search = new RecordingSearch();
        var vm = new SearchViewModel(search, () => [], TestImports.None) { InputDispatcher = queue };
        vm.Activate();
        vm.SetInputComposition(true);
        vm.QueryText = "zhi";
        vm.QueryText = "纸";
        Assert.Equal(1, search.Calls);
        vm.SetInputComposition(false);
        vm.QueryText = "纸鸢";
        Assert.Equal(1, search.Calls);
        queue.Drain();
        await Settled(vm);
        Assert.Equal(2, search.Calls);
        Assert.Equal("纸鸢", search.Last!.Text);
    }

    private sealed class InputTurn : SynchronizationContext
    {
        private readonly Queue<Action> callbacks = new();
        public override void Post(SendOrPostCallback callback, object? state) => callbacks.Enqueue(() => callback(state));
        public void Drain()
        {
            while (callbacks.TryDequeue(out var callback)) callback();
        }
    }

    [Fact]
    public async Task Replacing_a_search_with_inline_cancellation_keeps_the_new_request_busy_and_issues_it_once()
    {
        var search = new InlineCancellationSearch();
        var vm = new SearchViewModel(search, () => [], TestImports.None);
        // The service completes its first request synchronously inside CancellationTokenSource.Cancel.
        bool lostBusy = await Task.Run(() =>
        {
            vm.Activate();
            bool replacing = true, cleared = false;
            vm.PropertyChanged += (_, e) =>
            {
                if (replacing && e.PropertyName == nameof(vm.IsBusy) && !vm.IsBusy) cleared = true;
            };
            vm.QueryText = "replacement";
            replacing = false;
            return cleared;
        });
        await Settled(vm);
        Assert.False(lostBusy);
        Assert.Equal(2, search.Calls);
        vm.Deactivate();
    }

    private sealed class InlineCancellationSearch : IFileSearch
    {
        public int Calls;
        public Task<SearchPage> SearchAsync(SearchRequest request, IReadOnlyList<SearchFile> batch,
            IProgress<SearchProgress>? progress, CancellationToken token)
        {
            if (Interlocked.Increment(ref Calls) > 1) return Task.FromResult(new SearchPage([], 0, "test"));
            var completion = new TaskCompletionSource<SearchPage>();
            token.Register(() => completion.TrySetCanceled(token));
            return completion.Task;
        }
        public void InvalidateFolder() { }
    }

    [Fact]
    public async Task Count_strip_survives_updates_and_marks_retained_results()
    {
        var vm = new SearchViewModel(new RecordingSearch(), () => [], TestImports.None);
        vm.Activate(); vm.SelectionCount = 1;
        Assert.Equal("匹配 201 项 · 已加载 1 项 · 已选 1 项", vm.ResultCountLabel);
        vm.QueryText = "new";
        Assert.StartsWith("上次结果 · 匹配 201 项 · 已加载 1 项 · 已选 1 项", vm.ResultCountLabel);
        await Settled(vm);
        Assert.Equal("匹配 201 项 · 已加载 1 项 · 已选 0 项", vm.ResultCountLabel);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Count_binding_updates_when_folder_source_is_missing_or_refresh_is_cancelled(bool missingFolder)
    {
        var vm = new SearchViewModel(new RecordingSearch(), () => [], TestImports.None);
        vm.Activate();
        var displayed = vm.ResultCountLabel;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.ResultCountLabel)) displayed = vm.ResultCountLabel; };
        if (missingFolder)
        {
            vm.ScopeIndex = (int)SearchScope.Folder;
            Assert.Empty(vm.Results);
            Assert.Equal("匹配 — 项 · 已加载 0 项 · 已选 0 项", displayed);
        }
        else
        {
            vm.QueryText = "new";
            vm.QueryText = string.Empty;
            vm.CancelCommand.Execute(null);
            Assert.False(vm.IsBusy);
            Assert.Equal("匹配 201 项 · 已加载 1 项 · 已选 0 项", displayed);
        }
    }

    [Theory]
    [InlineData("-1", "10")]
    [InlineData("20", "10")]
    [InlineData("abc", "10")]
    [InlineData("", "")]
    [InlineData("999999999999999999999999999", "")]
    public void Invalid_custom_size_does_not_query_or_erase_previous_results(string minimum, string maximum)
    {
        var search = new RecordingSearch();
        var vm = new SearchViewModel(search, () => [], TestImports.None);
        vm.Activate();
        var results = vm.Results;
        vm.SizeIndex = 6; vm.CustomMinimum = minimum; vm.CustomMaximum = maximum;
        Assert.True(vm.HasFilterError);
        Assert.False(vm.IsBusy);
        Assert.False(vm.CanUseResults);
        Assert.Same(results, vm.Results);
        Assert.Equal(1, search.Calls);
    }

    [Fact]
    public async Task Custom_size_converts_units_and_rounds_to_integer_byte_bounds()
    {
        var search = new RecordingSearch();
        var vm = new SearchViewModel(search, () => [], TestImports.None)
        { SizeIndex = 6, SizeUnitIndex = 1, CustomMinimum = "1.1", CustomMaximum = "1.2" };
        vm.Activate();
        Assert.Equal(1127, search.Last!.MinimumSize);
        Assert.Equal(1228, search.Last.MaximumSize);
        vm.CustomMinimum = string.Empty;
        await Settled(vm);
        Assert.Null(search.Last.MinimumSize);
        Assert.Equal(1228, search.Last.MaximumSize);
        vm.CustomMaximum = "0";
        await Settled(vm);
        Assert.Equal(0, search.Last.MaximumSize);
        Assert.False(vm.HasFilterError);
    }

    [Fact]
    public async Task Custom_dates_use_local_midnights_and_include_the_end_day()
    {
        var search = new RecordingSearch();
        var day = new DateTimeOffset(2026, 10, 30, 14, 0, 0, TimeSpan.FromHours(8));
        var vm = new SearchViewModel(search, () => [], TestImports.None)
        { DateIndex = 4, CustomDateFrom = day, CustomDateThrough = day };
        vm.Activate();
        Assert.Equal(new DateTime(2026, 10, 30), search.Last!.ModifiedFrom!.Value.LocalDateTime);
        Assert.Equal(new DateTime(2026, 10, 31), search.Last.ModifiedBefore!.Value.LocalDateTime);
        vm.CustomDateFrom = day.AddDays(1);
        Assert.True(vm.HasFilterError);
        Assert.Equal(1, search.Calls);
        vm.CustomDateFrom = null;
        await Settled(vm);
        Assert.Null(search.Last.ModifiedFrom);
        Assert.NotNull(search.Last.ModifiedBefore);
    }

    [Fact]
    public async Task Returning_from_an_interrupted_page_allows_index_updates()
    {
        var search = new RecordingSearch { HoldNextPage = true };
        var vm = new SearchViewModel(search, () => [], TestImports.None);
        vm.Activate();
        var pending = vm.LoadMoreCommand.ExecuteAsync(null);
        vm.Deactivate();
        vm.Activate();
        Assert.False(vm.IsCancelled);
        search.NextPage.SetResult(new([], 0, "stale"));
        await pending;
        Assert.Single(vm.Results);
        vm.Deactivate();
    }

    [Fact]
    public async Task Refresh_does_not_pin_a_deleted_final_row()
    {
        var service = new Pages { Count = 100 };
        var vm = new SearchViewModel(service, () => [], TestImports.None);
        vm.Activate();
        vm.SelectedItem = vm.Results[^1];
        vm.SelectionCount = 1;
        service.Count = 99;
        vm.IndexChanged();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (vm.Total != 99) await Task.Delay(20, timeout.Token);
        Assert.Equal(99, vm.Results.Count);
        Assert.Null(vm.SelectedItem);
        vm.Deactivate();
    }

    [Fact]
    public async Task Repeated_load_more_requests_share_the_single_in_flight_page()
    {
        var search = new RecordingSearch { HoldNextPage = true };
        var vm = new SearchViewModel(search, () => [], TestImports.None);
        vm.Activate();
        var first = vm.LoadMoreCommand.ExecuteAsync(null);
        await vm.LoadMoreCommand.ExecuteAsync(null);
        await vm.LoadMoreCommand.ExecuteAsync(null);
        Assert.Equal(2, search.Calls);
        Assert.Equal(1, search.Last!.Offset);
        search.NextPage.SetResult(new([new(@"D:\second.txt", false, 2, null)], 2, "test"));
        await first;
        Assert.Equal("匹配 2 项 · 已加载 2 项 · 已选 0 项", vm.ResultCountLabel);
    }

    [Fact]
    public void Progress_is_throttled_before_dispatch_but_stage_changes_are_immediate()
    {
        var clock = new ManualClock();
        var progress = new RecordedProgress();
        var throttle = new ThrottledSearchProgress(progress, clock);
        for (var i = 0; i < 1000; i++) throttle.Report(new(i, "test"));
        Assert.Single(progress.Values);
        clock.Milliseconds = 99; throttle.Report(new(1000, "test"));
        Assert.Single(progress.Values);
        clock.Milliseconds = 100; throttle.Report(new(1001, "test"));
        Assert.Equal(2, progress.Values.Count);
        throttle.Report(new(1002, "test", "正在准备索引"));
        Assert.Equal(3, progress.Values.Count);
    }

    internal static async Task Settled(SearchViewModel vm)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (vm.IsBusy) await Task.Delay(10, timeout.Token);
    }

    internal sealed class RecordingSearch : IFileSearch
    {
        public int Calls;
        public SearchRequest? Last;
        public bool HoldNextPage;
        public TaskCompletionSource<SearchPage> NextPage { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<SearchPage> SearchAsync(SearchRequest request, IReadOnlyList<SearchFile> batch, IProgress<SearchProgress>? progress, CancellationToken cancellationToken)
        {
            Calls++; Last = request;
            return request.Offset > 0 && HoldNextPage ? NextPage.Task
                : Task.FromResult(new SearchPage([new(@"D:\first.txt", false, 1, null)], 201, "test"));
        }
        public void InvalidateFolder() { }
    }
    private sealed class ManualClock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }
    private sealed class RecordedProgress : IProgress<SearchProgress>
    {
        public List<SearchProgress> Values { get; } = [];
        public void Report(SearchProgress value) => Values.Add(value);
    }
}
