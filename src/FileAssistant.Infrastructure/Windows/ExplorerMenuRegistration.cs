using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using FileAssistant.Core.Settings;
using static FileAssistant.Core.Settings.ExplorerMenuItems;

namespace FileAssistant.Infrastructure.Windows;

public static class ExplorerMenuRegistration
{
    private const string State = "FileKite.Menu.Installation";
    private static readonly (string Class, string Kind, ExplorerMenuItems Actions)[] Targets =
    [
        ("*", "File", Stage | Rename | ExplorerMenuItems.Convert | Organize | Unlock),
        ("Directory", "Directory", Stage | Search | Rename | Organize | Analyze | ExplorerMenuItems.Duplicates | Unlock),
        (@"Directory\Background", "Background", Stage | Search | Create | Analyze | ExplorerMenuItems.Duplicates),
        ("Drive", "Drive", Search | Analyze | ExplorerMenuItems.Duplicates)
    ];

    public static void Apply(bool enabled, string executable, string? isolatedProfile, ExplorerMenuItems selected = All,
        Func<string, string, string>? translate = null)
    {
        string key = isolatedProfile is null ? @"Software\Classes" : IsolatedKey(isolatedProfile);
        if (enabled && (selected & All) != None)
        {
            using var classes = Registry.CurrentUser.CreateSubKey(key);
            Install(classes, executable, selected, translate);
        }
        else
        {
            bool empty = false;
            using (var classes = Registry.CurrentUser.OpenSubKey(key, writable: true))
            {
                if (classes is not null)
                {
                    Remove(classes);
                    empty = classes.SubKeyCount == 0 && classes.ValueCount == 0;
                }
            }
            if (isolatedProfile is not null && empty) Registry.CurrentUser.DeleteSubKey(key, throwOnMissingSubKey: false);
        }
        if (isolatedProfile is null) SHChangeNotify(0x08000000, 0, 0, 0);
    }

    public static string IsolatedKey(string profile) => @"Software\FileKite.MenuProbe." +
        System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(profile).ToUpperInvariant())))[..20];

    public static void Install(RegistryKey classes, string executable, ExplorerMenuItems selected = All,
        Func<string, string, string>? translate = null)
    {
        if (!Path.IsPathFullyQualified(executable) || executable.Contains('"')) throw new ArgumentException("应用路径无效。");
        Remove(classes); // Also migrate the old unnumbered verb keys and drop unchecked commands.
        if ((selected & All) == None) return;
        using var state = classes.CreateSubKey(State);
        var created = new HashSet<string>((string[]?)state.GetValue("Parents") ?? [], StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var (target, kind, actions) in Targets)
            {
                var visible = ExplorerMenuCatalog.Commands.Where(c => (selected & actions & c.Item) != 0).ToArray();
                if (visible.Length == 0) continue;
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
                for (int i = 0; i < visible.Length; i++)
                {
                    var entry = visible[i];
                    string action = entry.Item.ToString().ToLowerInvariant();
                    using var verb = classes.CreateSubKey(verbs + @"\shell\" + $"{i:D2}-{action}");
                    verb.SetValue("MUIVerb", translate?.Invoke(entry.Label, entry.English) ?? entry.Label);
                    if (i + 1 < visible.Length && entry.Group != visible[i + 1].Group)
                        verb.SetValue("CommandFlags", 0x40, RegistryValueKind.DWord); // ECF_SEPARATORAFTER on a subverb
                    verb.SetValue("MultiSelectModel", "Document");
                    using var command = verb.CreateSubKey("command");
                    // A quoted drive root ends in a backslash. Append a directory component before quoting it.
                    var argument = kind == "Background" ? @"%V\." : kind == "Drive" ? @"%1\." : "%1";
                    command.SetValue("", $"\"{executable}\" --filekite {action} \"{argument}\"");
                }
                using var menu = classes.CreateSubKey(parent + @"\FileKite");
                menu.SetValue("MUIVerb", translate?.Invoke("纸鸢 · FileKite", "FileKite") ?? "纸鸢 · FileKite");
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
