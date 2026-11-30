using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace FileAssistant.Infrastructure.Windows;

public static class ExplorerMenuRegistration
{
    private const string State = "FileKite.Menu.Installation";
    private static readonly (string Class, string Kind, string[] Actions)[] Targets =
    [
        ("*", "File", ["stage", "rename", "convert"]),
        ("Directory", "Directory", ["stage", "rename", "analyze"]),
        (@"Directory\Background", "Background", ["stage", "analyze"]),
        ("Drive", "Drive", ["analyze"])
    ];

    public static void Apply(bool enabled, string executable, string? isolatedProfile)
    {
        string key = isolatedProfile is null ? @"Software\Classes" : IsolatedKey(isolatedProfile);
        if (enabled)
        {
            using var classes = Registry.CurrentUser.CreateSubKey(key);
            Install(classes, executable);
        }
        else
        {
            using (var classes = Registry.CurrentUser.OpenSubKey(key, writable: true))
                if (classes is not null) Remove(classes);
            if (isolatedProfile is not null) Registry.CurrentUser.DeleteSubKey(key, throwOnMissingSubKey: false);
        }
        if (isolatedProfile is null) SHChangeNotify(0x08000000, 0, 0, 0);
    }

    public static string IsolatedKey(string profile) => @"Software\FileKite.MenuProbe." +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(profile).ToUpperInvariant())))[..20];

    public static void Install(RegistryKey classes, string executable)
    {
        if (!Path.IsPathFullyQualified(executable) || executable.Contains('"')) throw new ArgumentException("应用路径无效。");
        using var state = classes.CreateSubKey(State);
        var created = new HashSet<string>((string[]?)state.GetValue("Parents") ?? [], StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var (target, kind, actions) in Targets)
            {
                string parent = "";
                foreach (string part in (target + @"\shell").Split('\\'))
                {
                    parent = parent.Length == 0 ? part : parent + "\\" + part;
                    using var existing = classes.OpenSubKey(parent);
                    if (existing is not null) continue;
                    created.Add(parent);
                    state.SetValue("Parents", created.ToArray(), RegistryValueKind.MultiString);
                    using var added = classes.CreateSubKey(parent);
                }
                string verbs = "FileKite.Menu." + kind;
                foreach (var action in actions)
                {
                    using var verb = classes.CreateSubKey(verbs + @"\shell\" + action);
                    verb.SetValue("MUIVerb", action switch { "stage" => "加入暂存区", "rename" => "批量改名", "convert" => "格式转换", _ => "分析此文件夹空间" });
                    verb.SetValue("MultiSelectModel", "Document");
                    using var command = verb.CreateSubKey("command");
                    // A quoted drive root ends in a backslash. Append a directory component before quoting it.
                    var argument = kind == "Background" ? @"%V\." : kind == "Drive" ? @"%1\." : "%1";
                    command.SetValue("", $"\"{executable}\" --filekite {action} \"{argument}\"");
                }
                using var menu = classes.CreateSubKey(parent + @"\FileKite");
                menu.SetValue("MUIVerb", "纸鸢 · FileKite");
                menu.SetValue("Icon", $"\"{executable}\",0");
                menu.SetValue("ExtendedSubCommandsKey", verbs);
                menu.SetValue("MultiSelectModel", "Document");
            }
        }
        catch { Remove(classes); throw; }
    }

    public static void Remove(RegistryKey classes)
    {
        string[] parents;
        using (var state = classes.OpenSubKey(State)) parents = (string[]?)state?.GetValue("Parents") ?? [];
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (target, kind, _) in Targets)
        {
            classes.DeleteSubKeyTree(target + @"\shell\FileKite", false);
            classes.DeleteSubKeyTree("FileKite.Menu." + kind, false);
            string parent = "";
            foreach (string part in (target + @"\shell").Split('\\'))
            {
                parent = parent.Length == 0 ? part : parent + "\\" + part;
                allowed.Add(parent);
            }
        }
        foreach (var parent in parents.Where(allowed.Contains).OrderByDescending(p => p.Length))
        {
            using var value = classes.OpenSubKey(parent);
            if (value is { SubKeyCount: 0, ValueCount: 0 }) classes.DeleteSubKey(parent, false);
        }
        classes.DeleteSubKeyTree(State, false);
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
