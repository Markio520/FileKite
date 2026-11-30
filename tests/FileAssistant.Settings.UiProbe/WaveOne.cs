using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.Duplicates;
using FileAssistant.App.Features.FloatingSearch;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Settings;
using FileAssistant.Indexing.Windows;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using MainApp = FileAssistant.App.App;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static string SeedWaveFiles()
    {
        var root = Directory.CreateDirectory(Path.Join(profile, "samples")).FullName;
        var exact = Directory.CreateDirectory(Path.Join(root, "exact")).FullName;
        var images = Directory.CreateDirectory(Path.Join(root, "images")).FullName;
        var rng = new Random(120);
        var data = new byte[512 * 1024];
        for (int i = 0; i < 32; i++)
        {
            rng.NextBytes(data);
            File.WriteAllBytes(Path.Join(exact, $"copy-{i:D2}-a.bin"), data);
            File.WriteAllBytes(Path.Join(exact, $"copy-{i:D2}-b.bin"), data);
            data[data.Length / 2] ^= 255;
            File.WriteAllBytes(Path.Join(exact, $"collision-{i:D2}.bin"), data);
        }
        for (int i = 0; i < 200; i++) File.WriteAllBytes(Path.Join(exact, $"single-{i}.txt"), new byte[1 + i]);
        for (int i = 0; i < 12; i++)
        {
            WriteBmp(Path.Join(images, $"scene-{i:D2}-a.bmp"), 48, i);
            WriteBmp(Path.Join(images, $"scene-{i:D2}-b.bmp"), 96, i);
        }
        var app = Environment.GetEnvironmentVariable("FILEKITE_WAVE_FIXTURE");
        if (string.IsNullOrEmpty(app) || !File.Exists(app)) throw new InvalidOperationException("A windowless test executable is required.");
        foreach (string folder in new[] { "alpha", "beta" })
            File.Copy(app, Path.Join(Directory.CreateDirectory(Path.Join(root, folder)).FullName, "WaveTool.exe"), true);
        if (ModeName == "wave-one")
        {
            File.Copy(app, Path.Join(Directory.CreateDirectory(Path.Join(root,"tools")).FullName,"图像校验器.exe"),true);

        }
        return root;
    }

    private static void WriteBmp(string path, int side, int scene)
    {
        using var stream = new BinaryWriter(File.Create(path));
        stream.Write((ushort)0x4d42); stream.Write(54 + side * side * 3); stream.Write(0); stream.Write(54);
        stream.Write(40); stream.Write(side); stream.Write(side); stream.Write((ushort)1); stream.Write((ushort)24);
        for (int i = 0; i < 6; i++) stream.Write(0);
        for (int y = 0; y < side; y++) for (int x = 0; x < side; x++)
        {
            int block = ((x * 6 / side + 2 * (y * 6 / side) + scene) % 5) * 34;
            stream.Write((byte)(block + scene * 5)); stream.Write((byte)(block + scene * 7)); stream.Write((byte)(block + scene * 9));
        }
    }

    private async Task CheckWaveOne(SharedIndexEngine index, WorkspacePage workspace, string root)
    {
        await PreparePhotosAsync(root);
        foreach (string theme in new[]{"sand","charcoal"})
        {
            var demo=Path.Join(root,theme);
            foreach(var folder in new[]{"成片归档","桌面临时导出"})
            {
                var dir=Directory.CreateDirectory(Path.Join(demo,folder)).FullName;
                foreach(var (name,length) in new[]{("海边旅行.mp4",2300000),("冬季素材.zip",950000),("拍摄记录.pdf",370000),("小便签.txt",12)})
                    File.WriteAllBytes(Path.Join(dir,name),new byte[length]);
                var photo=Directory.GetFiles(Path.Join(root,"images"),"风景照片-原图*").Single();
                File.Copy(photo,Path.Join(dir,Path.GetFileName(photo)));
            }
        }
        Log("Synchronizing isolated index");
        await index.SynchronizeAsync();
        Log("Installing desktop shell");
        var type = typeof(MainApp);
        var launcherField = type.GetField("launcher", InstancePrivate)!;

        type.GetMethod("InstallDesktopShell", InstancePrivate)!.Invoke(this, null);
        try
        {
            Log("Opening general settings");
            var opening = workspace.OpenSettingsAsync(initialPage: "general");
            var settings = await Opened(workspace, opening);
            var menu = Elements(settings).OfType<ToggleSwitch>().Single(s => AutomationProperties.GetName(s) == "资源管理器右键菜单");
            string key = ExplorerMenuRegistration.IsolatedKey(profile);
            menu.IsOn = true;
            await Until(() => Preferences.Current.ExplorerMenu, "Menu registration failed.");
            using (var installed = Registry.CurrentUser.OpenSubKey(key + @"\Directory\shell\FileKite"))
                Require(installed?.GetValue("MUIVerb") as string == "纸鸢 · FileKite", "Cascade missing.");
            menu.IsOn = false;
            await Until(() => !Preferences.Current.ExplorerMenu, "Menu removal failed.");
            using (var removed = Registry.CurrentUser.OpenSubKey(key)) Require(removed is null, "Registration left keys behind.");
            await Navigate(settings,"storage");
            var sizeAction=Elements(settings).OfType<Button>().First(b=>b.Content as string=="管理引擎");
            var sizeGrid=(Grid)sizeAction.Parent;
            var sizeValue=sizeGrid.Children.OfType<TextBlock>().Single();
            var centerValue=sizeValue.TransformToVisual(sizeGrid).TransformPoint(new(0,sizeValue.ActualHeight/2)).Y;
            var centerAction=sizeAction.TransformToVisual(sizeGrid).TransformPoint(new(0,sizeAction.ActualHeight/2)).Y;
            Require(Math.Abs(centerValue-centerAction)<1.1,"Storage size and button centers differ.");
            await SaveWorkspacePhoto("storage-alignment");
            settings.Hide(); await opening;
            evidence.Add(new { menuToggle = "on/off", isolatedHiveRemoved = true });

            Window.AppWindow.Hide();
            Require(launcherField.GetValue(this) is null, "Floating window existed before first hotkey.");
            SendWaveMessage(WindowHandle, 0x0312, (int)ShortcutAction.GlobalSearch + 101, 0);
            await Until(() => launcherField.GetValue(this) is Window w && w.AppWindow.IsVisible, "Global hotkey failed.");
            Require(type.Assembly.GetType("FileAssistant.App.Features.Duplicates.DuplicateWindow") is null, "Standalone duplicate window still shipped.");
            var floating = (LauncherWindow)launcherField.GetValue(this)!;
            var surface = (FrameworkElement)floating.Content;
            var query = (TextBox)surface.FindName("Query");
            var results = (ListView)surface.FindName("Results");
            var counts = typeof(LauncherWindow).GetField("favorites",InstancePrivate)!;
            await Until(() => Elements(surface).OfType<Button>().Any(b => b.Visibility == Visibility.Visible && b.Content as string == "+ 添加程序"), "Empty collection did not offer Add program.");
            await CheckLauncherFrame(floating, surface);
            var layer = (Grid)surface.FindName("ActionLayer");
            string firstApp = Path.Join(root,"alpha","WaveTool.exe"), secondApp = Path.Join(root,"beta","WaveTool.exe");
            var store = typeof(LauncherWindow).GetField("search",InstancePrivate)!.GetValue(floating)!;
            var mark = store.GetType().GetMethod("ChangeAsync")!;
            await (Task)mark.Invoke(store,[firstApp,false])!;
            var add = typeof(LauncherWindow).GetMethod("AddPrograms",InstancePrivate)!;
            await (Task)add.Invoke(floating,[new[] { secondApp, Path.Join(root,"tools","图像校验器.exe"), secondApp, Path.Join(root,"exact","single-0.txt") }])!;
            var action = typeof(LauncherWindow).GetMethod("ActAsync", InstancePrivate)!;
            var toggle = typeof(LauncherWindow).GetMethod("ToggleActions",InstancePrivate)!;
            var filterLabel = (TextBlock)surface.FindName("FilterName");
            var filters = new HashSet<string>();
            string initialFilter = filterLabel.Text;
            for (int i=0;i<7;i++)
            {
                var before = filterLabel.Text;
                query.Focus(FocusState.Programmatic);
                Require(await TargetedKeyAsync(0x09,0,() => filterLabel.Text!=before),"Tab did not cycle the search filter.");
                filters.Add(filterLabel.Text);
            }
            Require(filters.Count==7 && filterLabel.Text==initialFilter,"Filter cycle did not restore starting scope.");
            foreach (var (light, palette) in new[] { (true,"sand"), (false,"charcoal") })
            {
                await Preferences.UpdateAsync(s => s with { Mode = light ? AppearanceMode.Light : AppearanceMode.Dark, Palette = palette });
                query.Text = "";
                await Until(() => surface.ActualTheme == (light ? ElementTheme.Light : ElementTheme.Dark) && counts.GetValue(floating) is LauncherRow[] { Length:2 } && results.Items.Count == 3, "Home groups or live theme missing.");
                await Settle(surface);
                await SavePng(surface,$"{palette}-launcher-home");
                query.Text = "WaveTool";
                await Until(() => results.Items.Count == 2 && results.Items.OfType<LauncherRow>().All(r => r.Name == "WaveTool.exe"), "Missing same-name results.");
                Require(results.Items[0] is LauncherRow { Pinned:true, Difference:"beta" } && ((LauncherRow)results.Items[1]).Difference == "alpha", "Pinned order or path distinction failed.");
                results.SelectedIndex = 0;
                query.Focus(FocusState.Programmatic);
                bool keyboardMenu = await TargetedKeyAsync(0x4B,0x11,() => layer.Visibility == Visibility.Visible);
                evidence.Add(new { paletteInput=palette, ctrlKNativeMessage=keyboardMenu });
                Require(keyboardMenu,"Ctrl+K did not open the action menu.");
                await Until(() => layer.Visibility == Visibility.Visible && ((StackPanel)surface.FindName("ActionItems")).Children.Count == 6, "Action menu unavailable.");
                await Settle(surface);
                await SavePng(surface,$"{palette}-launcher-actions");
                toggle.Invoke(floating,null);
            }
            await CheckPaletteColors(surface, query);
            var selected = (LauncherRow)results.Items[0];
            query.Focus(FocusState.Programmatic);
            Require(await TargetedKeyAsync(0x50,0x11,() => results.Items.OfType<LauncherRow>().Any(r=>r.Item.Path==secondApp && !r.Pinned)),"Ctrl+P did not remove the favorite.");
            Require(await TargetedKeyAsync(0x50,0x11,() => results.Items.OfType<LauncherRow>().FirstOrDefault() is { Pinned:true } pin && pin.Item.Path==secondApp),"Ctrl+P did not restore the selected favorite.");
            Require(await TargetedKeyAsync(0x4B,0x11,() => layer.Visibility == Visibility.Visible),"Could not reopen the action menu.");
            var secondAction = ((StackPanel)surface.FindName("ActionItems")).Children[1];
            Require(await TargetedKeyAsync(0x28,0,() => ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(surface.XamlRoot), secondAction)),"Down arrow did not select the next action.");
            Require(await TargetedKeyAsync(0x53,0x11,() => layer.Visibility == Visibility.Collapsed && Workspace.SearchEntries.Any(f=>f.FullPath==secondApp)),"Ctrl+S in the action menu did not stage the selected path.");
            var preview = (Task)action.Invoke(floating,[selected,"preview"])!;
            var quick = await WaitDialog(surface); quick.Hide(); await preview;
            query.Text = "";
            await Until(()=>counts.GetValue(floating) is LauncherRow[] { Length:2 } && results.Items.Count==3,"Favorite slots unavailable.");
            query.Focus(FocusState.Programmatic);
            var slot = Array.FindIndex((LauncherRow[])counts.GetValue(floating)!,r=>r.Item.Path==secondApp);
            Require(slot>=0,"Chosen path missing from numbered favorites.");
            bool altOpened = await TargetedKeyAsync(0x31+slot,0x12,()=>!floating.AppWindow.IsVisible);
            Require(altOpened,"Alt plus the favorite number did not launch the selected application.");
            await Until(() => File.Exists(Path.Join(root,"beta","started.txt")), "Wrong same-name program.");
            evidence.Add(new { nativeTabScopes=filters.Count,nativeCtrlP=true,nativeCtrlS=true,menuArrowNavigation=true,nativeAltDigit=altOpened,slot=slot+1 });
            await Until(() => launcherField.GetValue(this) is null, "Hidden tree remained after 20 seconds.",28);
            Require(results.ItemsSource is null && counts.GetValue(floating) is LauncherRow[] { Length:0 }, "Results remained after retirement.");
            evidence.Add(new { favorites=2, recentlyLaunched=1, actions=6, distinctFolders=new[]{"alpha","beta"}, hiddenTreeReleased=true });
            Window.AppWindow.Show(); Window.Activate();
            await ResizeWindow((FrameworkElement)Window.Content, 1240, 820);
            var dup = type.GetMethod("ShowDuplicates", BindingFlags.NonPublic | BindingFlags.Static)!;
            var navigate = typeof(WorkspacePage).GetMethod("NavigateTo",InstancePrivate)!;
            string exact = Path.Join(root,"exact"), images = Path.Join(root,"images");
            navigate.Invoke(workspace,["search"]);
            dup.Invoke(null,[null,Path.Join(exact,"copy-15-a.bin")]);
            var page = (DuplicateView)((ContentPresenter)workspace.FindName("DuplicateHost")).Content;
            var list = (ListView)page.FindName("ResultList");
            var gallery = (GridView)page.FindName("GalleryStage");
            var mode = (SelectionDropDown)page.FindName("Mode");
            var small = (CheckBox)page.FindName("IncludeSmall");
            var start = (Button)page.FindName("PrimaryActionButton");
            async Task Ready()
            {
                await Until(() => start.Content as string == "移入回收站" &&
                    (list.Items.Count > 0 || gallery.Items.Count > 0), "Duplicate results did not finish.", 45);
                await Settle(page);
            }
            await Ready();
            Require(list.Items.Count == 1 && ((DuplicateGroupRow)list.Items[0]).CopyCount == 2, "Reference route did not isolate the requested file.");
            async Task Range(string path, int kind)
            {
                mode.SelectedValue = kind;
                dup.Invoke(null, [path, null]);
                await Ready();
            }
            await CheckPaletteColors(page, (TextBox)page.FindName("SearchFilterBox"));
            foreach (var (light, palette) in new[] { (true, "sand"), (false, "charcoal") })
            {
                await Preferences.UpdateAsync(s => s with { Mode = light ? AppearanceMode.Light : AppearanceMode.Dark, Palette = palette });
                await Until(() => page.ActualTheme == (light ? ElementTheme.Light : ElementTheme.Dark), "Theme did not settle.");
                small.IsChecked = false;
                await Range(Path.Join(root, palette), 0);
                InvokeButton((Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)page.FindName("ListViewToggle"));
                Require(list.Items.Count == 4, "Default small-file filtering failed.");
                await Settle(page);
                await SaveWorkspacePhoto($"{palette}-exact-results");
                small.IsChecked = true;
                await Range(images, 1);
                var photo = (DuplicateGroupRow)gallery.Items[0];
                Require(photo.Group.Similarity >= 88 && photo.Group.ImageSizes is { } sizes &&
                    photo.Review.Original == photo.Group.Files.MaxBy(f => (long)sizes[f.Path].Width * sizes[f.Path].Height), "Image score or original resolution policy failed.");
                await Until(() => ((Image)page.FindName("HeroImage")).Source is not null, "Missing the original photo preview.");
                await SaveWorkspacePhoto($"{palette}-photos");
                typeof(DuplicateView).GetMethod("ToggleCompare", InstancePrivate)!.Invoke(page, null);
                await Until(() => Elements((Grid)page.FindName("LargePair")).OfType<Image>().Count(i => i.Source is not null) == 2, "Full photo comparison failed.");
                InvokeButton((Button)page.FindName("CloseExpanded"));
            }
            evidence.Add(new { standalone = true, referenceAutoScan = true, defaultSmallFilter = true, scannedScores = true, largestOriginal = true });
            InvokeButton((Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)page.FindName("ListViewToggle"));
            mode.SelectedValue = 0;
            await CheckDuplicateSelection(page, root);
            int finalGroups = list.Items.Count;
            await (Task)typeof(DuplicateView).GetMethod("StopAsync", InstancePrivate)!.Invoke(page, null)!;
            Require(list.Items.Count == 0, "Closing the duplicate page kept result visuals attached.");
            typeof(WorkspacePage).GetMethod("RestoreDuplicatesAfterFailedClose", InstancePrivate)!.Invoke(workspace, null);
            Require(finalGroups == 1 && list.Items.Count == finalGroups, "Closing retry did not restore the current duplicate page.");
            evidence.Add(new { duplicatePageRestoredAfterCloseRetry = true });
            foreach (var method in new[] { DuplicateMode.Exact, DuplicateMode.SimilarImages })
            {
                var scope = method == DuplicateMode.Exact ? exact : images;
                for (int round = 1; round <= 3; round++)
                {
                    var timer = Stopwatch.StartNew();
                    var candidates = await index.FindDuplicateCandidatesAsync(scope, method, null, default);
                    var filterMs = timer.Elapsed.TotalMilliseconds;
                    var report = await new DuplicateScanner().ScanAsync(candidates, method, 88, null, null, default);
                    evidence.Add(new { benchmark = method.ToString(), round, files = Directory.GetFiles(scope).Length, indexMs = filterMs,
                        hashAndGroupMs = report.Elapsed.TotalMilliseconds, totalMs = timer.Elapsed.TotalMilliseconds, report.Candidates,
                        report.PartialReads, report.FullReads, report.Skipped, groups = report.Groups.Count });
                }
            }
            await MeasurePipeAsync(root);
            await Task.Run(MeasureSizeIndex);
        }
        finally
        {
            if (Registry.CurrentUser.OpenSubKey(ExplorerMenuRegistration.IsolatedKey(profile)) is { } left)
            { left.Dispose(); ExplorerMenuRegistration.Apply(false, Environment.ProcessPath!, profile); }
            (type.GetField("trayDrop", InstancePrivate)?.GetValue(this) as IDisposable)?.Dispose();
            (type.GetField("shell", InstancePrivate)?.GetValue(this) as IDisposable)?.Dispose();
        }
    }

    private static async Task PreparePhotosAsync(string root)
    {
        string source = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"Web","Wallpaper","Spotlight","img14.jpg");
        if (!File.Exists(source)) source = Path.Join(root,"images","scene-00-b.bmp");
        var dir = Path.Join(root,"images");
        var original = Path.Join(dir,"风景照片-原图"+Path.GetExtension(source));
        var resized = Path.Join(dir,"风景照片-小图.jpg");
        File.Copy(source, original, true);
        using var input = await (await Windows.Storage.StorageFile.GetFileFromPathAsync(original)).OpenAsync(Windows.Storage.FileAccessMode.Read);
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(input);
        uint w = Math.Max(1,decoder.PixelWidth/2), h = Math.Max(1,decoder.PixelHeight/2);
        var pixels = await decoder.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
            new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth=w,ScaledHeight=h },Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
            Windows.Graphics.Imaging.ColorManagementMode.ColorManageToSRgb);
        File.WriteAllBytes(resized,[]);
        using (var output = await (await Windows.Storage.StorageFile.GetFileFromPathAsync(resized)).OpenAsync(Windows.Storage.FileAccessMode.ReadWrite))
        {
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId,output);
            encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,w,h,96,96,pixels.DetachPixelData());
            await encoder.FlushAsync();
        }
        File.SetLastWriteTimeUtc(resized,new DateTime(2025,5,2,12,0,0,DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(original,new DateTime(2026,11,22,12,0,0,DateTimeKind.Utc));
    }

    private static async Task CheckPaletteColors(FrameworkElement root, Control control)
    {
        var source = typeof(MainApp).Assembly.GetType("FileAssistant.App.Resources.WorkspaceMaterials")!.GetMethod("ThemeBrush")!;
        foreach (var name in new[] { "frost","linen","studio","sand","ocean","forest","espresso","charcoal" })
        {
            bool light = name is "frost" or "linen" or "studio" or "sand";
            await Preferences.UpdateAsync(s=>s with { Palette=name,Mode=light?AppearanceMode.Light:AppearanceMode.Dark });
            var theme = light ? ElementTheme.Light : ElementTheme.Dark;
            await Until(()=>root.ActualTheme==theme,"Palette brightness not applied.");
            await Task.Delay(60);
            Windows.UI.Color Color(string key) => ((Microsoft.UI.Xaml.Media.SolidColorBrush)source.Invoke(null,[theme,key])!).Color;
            var expected = Color(control is Button ? "WorkspaceAccentBrush" : "WorkspaceTextBrush");
            var actual = ((Microsoft.UI.Xaml.Media.SolidColorBrush)(control is Button ? control.Background : control.Foreground)).Color;
            Require(actual==expected, $"{name} {control.Name} expected {expected}, got {actual}.");
            evidence.Add(new { palette=name,control=control.Name,brush=actual.ToString(),text=Color("WorkspaceTextBrush").ToString(),secondary=Color("WorkspaceSecondaryBrush").ToString(),surface=Color("WorkspaceSurfaceBrush").ToString() });
        }
    }

    private static async Task<ContentDialog> WaitDialog(FrameworkElement owner)
    {
        ContentDialog? Dialog() => Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(owner.XamlRoot)
            .Select(p => p.Child).OfType<ContentDialog>().FirstOrDefault();
        await Until(() => Dialog() is not null, "Expected a native dialog.");
        await Task.Delay(250);
        return Dialog()!;
    }

    private static async Task MeasurePipeAsync(string root)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var channel = new InstanceActivation("FileKite-Wave1-" + Guid.NewGuid().ToString("N"));
        var queue = new ExplorerActivationQueue();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = Stopwatch.StartNew();
        var batches = new List<string[]>();
        long lastArrival = 0;
        var listening = channel.ListenAsync(args => { Interlocked.Exchange(ref lastArrival, Stopwatch.GetTimestamp()); queue.Post(args); },
            e => received.TrySetException(e), stop.Token);
        var reader = queue.RunAsync(request => { batches.Add(request.Paths); received.TrySetResult(); return Task.CompletedTask; }, stop.Token);
        try
        {
            var names = Directory.GetFiles(Path.Join(root, "exact"), "single-*.txt").Take(24).ToArray();
            await Task.WhenAll(names.Append(names[0]).Select(p => channel.SendAsync(["--filekite", "stage", p], stop.Token)));
            await received.Task.WaitAsync(stop.Token); double elapsed = clock.Elapsed.TotalMilliseconds;
            double afterLast = Stopwatch.GetElapsedTime(Interlocked.Read(ref lastArrival)).TotalMilliseconds;
            await Task.Delay(180);
            Require(batches.Count == 1 && batches[0].Order().SequenceEqual(names.Order()), "Pipe burst lost, duplicated, or split inputs.");
            evidence.Add(new { pipeMessages = 25, uniquePaths = 24, batches = batches.Count, elapsedMs = elapsed, afterLastMs = afterLast, debounceMs = 120 });
        }
        finally { stop.Cancel(); await Task.WhenAll(listening, reader); }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendWaveMessage(nint window, uint message, nint wp, nint lp);
}
