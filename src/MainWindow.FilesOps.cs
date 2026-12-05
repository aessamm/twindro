using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using static Twindro.L;

namespace Twindro;

// Phone files, part 2: everything that talks to the phone (list, find, copy, move, delete, push, pull) and the
// page actions that use it (paste, drag and drop, dialogs). One job runs at a time; the transfer strip shows it.
public sealed partial class MainWindow
{
    /// <summary>The running transfer. Kept on the window (not the page) so two jobs can never overlap, even if the page is rebuilt.</summary>
    sealed class FilesJob
    {
        public readonly CancellationTokenSource Cts = new();
        public string Verb = "";       // L key of the verb shown in the transfer strip
        public int Done, Total;
        public string Current = "";
        public double? Fraction;       // null = no way to tell how far it is
        public bool Failed;            // an error was already shown
    }

    sealed record ClipData(string Serial, string Op, List<string> Paths);
    sealed record TransferItem(string Src, string DestName, bool Replace);

    FilesJob? _filesJob;
    event Action? FilesJobChanged;

    void FilesNotify() => FilesJobChanged?.Invoke();

    /// <summary>Runs one job: shows it in the strip, always clears it. Returns true when it finished without error or cancel.</summary>
    async Task<bool> RunFilesJob(string verb, int total, Func<FilesJob, Task> body)
    {
        if (_filesJob != null)
        {
            ShowInfo(InfoBarSeverity.Informational, T("files.busy"), "");
            return false;
        }
        var job = new FilesJob { Verb = verb, Total = total };
        _filesJob = job;
        FilesNotify();
        try { await body(job); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log("[error] " + ex.Message);
            job.Failed = true;
            ShowInfo(InfoBarSeverity.Error, T("files.fail.job"), ex.Message);
        }
        bool cancelled = job.Cts.IsCancellationRequested;
        _filesJob = null;
        FilesNotify();
        job.Cts.Dispose();
        if (cancelled) ShowInfo(InfoBarSeverity.Informational, T("files.cancelled"), T("files.cancelled.d"));
        return !cancelled && !job.Failed;
    }

    void ShowAdbError(string title, string output) =>
        ShowInfo(InfoBarSeverity.Error, title, LastLine(output) is { Length: > 0 } last ? last : T("tools.unknown"), T("msg.showlog"), () => Go("log"));

    Task<(int Code, string Output)> PhoneShell(string serial, string command, CancellationToken ct = default, bool quiet = true) =>
        RunAdbAsync(new[] { "shell", command }, serial: serial, quiet: quiet, ct: ct);

    bool IsWritableFolder(string path) => RootOf(path).Length > 0;

    // =====================================================================  reading

    async Task<(bool Ok, List<FileEntry> Items, string Error)> FilesListAsync(string serial, string path, CancellationToken ct)
    {
        // The remote shell parses this string, so the folder is single-quoted inside it.
        var (code, output) = await PhoneShell(serial, "ls -la " + ShQuote(path.TrimEnd('/') + "/"), ct);
        if (ct.IsCancellationRequested) return (false, new(), "");
        var items = ParseListing(output, path);
        if (code != 0 && items.Count == 0)
        {
            Log("> ls " + path + "\n" + output);
            return (false, new(), output);
        }
        return (true, items, "");
    }

    /// <summary>The plain reason shown when a folder can't be opened.</summary>
    string FilesReason(string path, string output)
    {
        bool denied = output.Contains("Permission denied", StringComparison.OrdinalIgnoreCase);
        if (denied && (path.Contains("/Android/data", StringComparison.Ordinal) || path.Contains("/Android/obb", StringComparison.Ordinal)))
            return T("files.fail.perm");
        if (output.Contains("No such file", StringComparison.OrdinalIgnoreCase)) return T("files.fail.none");
        var last = LastLine(output);
        return last.Length > 0 ? last : T("tools.unknown");
    }

    /// <summary>Searches the folder and everything below it by file name. The first 500 matches.</summary>
    async Task<List<FileEntry>> FilesFindAsync(string serial, string dir, string text, CancellationToken ct)
    {
        var start = dir == "/" ? "/" : dir.TrimEnd('/') + "/"; // the slash makes find look through a symlink such as /sdcard
        var cmd = $"find {ShQuote(start)} -iname {ShQuote("*" + text + "*")} -exec ls -lad {{}} + 2>/dev/null | head -n 500";
        var (_, output) = await PhoneShell(serial, cmd, ct);
        var items = ParseListing(output, dir, fullPaths: true);
        return items.Where(e => e.Full.TrimEnd('/') != dir.TrimEnd('/')).ToList();
    }

    /// <summary>Names inside a phone folder (to find clashes). Empty when the folder can't be read.</summary>
    async Task<HashSet<string>> FilesNamesAsync(string serial, string dir)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (code, output) = await PhoneShell(serial, "ls -1A " + ShQuote(dir.TrimEnd('/') + "/"));
        if (code != 0) return set;
        foreach (var line in output.Split('\n'))
        {
            var n = line.TrimEnd('\r');
            if (n.Length > 0) set.Add(n);
        }
        return set;
    }

    /// <summary>Number of items and total size of a folder, or nulls when the phone would not say.</summary>
    async Task<(int? Items, long? Bytes)> FilesFolderStatsAsync(string serial, string path, CancellationToken ct)
    {
        var q = ShQuote(path);
        var (_, output) = await PhoneShell(serial, $"ls -1A {q} | wc -l; du -sk {q}", ct);
        int? items = null;
        long? bytes = null;
        var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count > 0 && int.TryParse(lines[0], out var n)) items = n;
        foreach (var l in lines.Skip(1))
        {
            var m = Regex.Match(l, @"^(\d+)\s");
            if (m.Success) { bytes = long.Parse(m.Groups[1].Value) * 1024; break; }
        }
        return (items, bytes);
    }

    static readonly Regex DfLine = new(@"(\d+)\s+(\d+)\s+(\d+)\s+\d+%", RegexOptions.Compiled);

    /// <summary>SD cards and USB drives (folders of /storage other than emulated and self), and free space of each storage.</summary>
    async Task ReadStorageAsync(string serial)
    {
        var vols = new List<Volume>();
        // Real folders only: links such as /storage/sdcard0 -> /sdcard are the internal storage again.
        var (code, output) = await PhoneShell(serial, "for d in /storage/*; do [ -d \"$d\" ] && [ ! -L \"$d\" ] && echo \"${d##*/}\"; done; true");
        if (code == 0)
        {
            var ids = output.Split('\n').Select(l => l.Trim())
                .Where(n => n.Length > 0 && n is not ("emulated" or "self") && Regex.IsMatch(n, @"^[A-Za-z0-9_-][\w.-]*$")).ToList();
            for (int i = 0; i < ids.Count; i++)
                vols.Add(new Volume("/storage/" + ids[i], ids.Count > 1 ? T("files.sd") + " " + (i + 1) : T("files.sd")));
        }
        _filesVolumes = vols;
        _filesSpace.Clear();
        foreach (var root in new[] { PhoneRoot }.Concat(vols.Select(v => v.Path)))
        {
            var (c, o) = await PhoneShell(serial, "df -k " + ShQuote(root));
            if (c != 0) continue;
            var ms = DfLine.Matches(o);
            if (ms.Count == 0) continue;
            var m = ms[^1];
            _filesSpace[root] = new Space(long.Parse(m.Groups[3].Value) * 1024, long.Parse(m.Groups[1].Value) * 1024);
        }
    }

    // =====================================================================  caches

    static string LocalData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static string ThumbDir => Path.Combine(LocalData, "Twindro", "thumbs");
    static string TempWork(string sub) => Path.Combine(Path.GetTempPath(), "Twindro", sub);

    /// <summary>Keeps the thumbnail cache under about 300 MB and removes old temporary copies.</summary>
    Task TrimFilesCachesAsync() => Task.Run(() =>
    {
        try
        {
            if (Directory.Exists(ThumbDir))
            {
                var files = new DirectoryInfo(ThumbDir).EnumerateFiles().ToList();
                foreach (var f in files.Where(f => f.Name.EndsWith(".part", StringComparison.Ordinal) && f.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1)))
                    try { f.Delete(); } catch { }
                var kept = files.Where(f => !f.Name.EndsWith(".part", StringComparison.Ordinal)).OrderBy(f => f.LastWriteTimeUtc).ToList();
                long total = kept.Sum(f => f.Length);
                const long cap = 300L * 1024 * 1024, goal = 240L * 1024 * 1024;
                if (total > cap)
                    foreach (var f in kept)
                    {
                        if (total <= goal) break;
                        try { total -= f.Length; f.Delete(); } catch { }
                    }
            }
            foreach (var sub in new[] { "clip", "open" })
            {
                var dir = TempWork(sub);
                if (!Directory.Exists(dir)) continue;
                foreach (var d in new DirectoryInfo(dir).EnumerateDirectories().Where(d => d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)))
                    try { d.Delete(true); } catch { }
            }
        }
        catch { /* cleaning is only tidiness */ }
    });

    // =====================================================================  jobs

    /// <summary>"name (2).ext", "name (3).ext"… the first one not in use.</summary>
    static string UniqueName(string name, ISet<string> existing, bool isDir)
    {
        var ext = isDir ? "" : Path.GetExtension(name);
        var stem = name[..^ext.Length];
        for (int i = 2; ; i++)
        {
            var candidate = $"{stem} ({i}){ext}";
            if (!existing.Contains(candidate)) return candidate;
        }
    }

    static long LocalBytes(string path)
    {
        try
        {
            if (File.Exists(path)) return new FileInfo(path).Length;
            if (Directory.Exists(path))
                return new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch { }
        return 0;
    }

    /// <summary>Copies phone items to a computer folder (adb pull). Folders come with everything inside.</summary>
    async Task<bool> FilesPullJob(string serial, List<FileEntry> items, string dest)
    {
        return await RunFilesJob("files.v.pull", items.Count, async job =>
        {
            var ct = job.Cts.Token;
            var sizes = new long[items.Count];
            bool known = true;
            for (int i = 0; i < items.Count; i++)
            {
                job.Current = items[i].Name;
                job.Fraction = null;
                FilesNotify();
                if (!items[i].IsDir) sizes[i] = items[i].Size;
                else if ((await FilesFolderStatsAsync(serial, items[i].Full, ct)).Bytes is long b) sizes[i] = b;
                else known = false;
                if (ct.IsCancellationRequested) return;
            }
            long total = sizes.Sum(), done = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                job.Done = i;
                job.Current = item.Name;
                job.Fraction = known && total > 0 ? (double)done / total : null;
                FilesNotify();
                var local = Path.Combine(dest, item.Name);
                var run = RunAdbAsync(new[] { "pull", item.Full, dest }, serial: serial, ct: ct);
                while (!run.IsCompleted)
                {
                    await Task.WhenAny(run, Task.Delay(400));
                    if (known && total > 0)
                    {
                        job.Fraction = (double)(done + Math.Min(LocalBytes(local), sizes[i])) / total;
                        FilesNotify();
                    }
                }
                var (code, output) = await run;
                if (ct.IsCancellationRequested) return;
                if (code != 0)
                {
                    job.Failed = true;
                    ShowAdbError(T("files.copy.fail").Replace("{0}", item.Name), output);
                    return;
                }
                done += sizes[i];
            }
            ShowInfo(InfoBarSeverity.Success, TN("files.copied", items.Count), dest, T("msg.openfolder"), () => OpenFolder(dest));
        });
    }

    /// <summary>Sends computer files and folders into a phone folder (adb push). Name = the name it gets on the phone.</summary>
    async Task<bool> FilesPushJob(string serial, List<(string Local, string Name)> items, string destDir)
    {
        return await RunFilesJob("files.v.push", items.Count, async job =>
        {
            var ct = job.Cts.Token;
            var sizes = items.Select(i => LocalBytes(i.Local)).ToList();
            long total = sizes.Sum(), done = 0;
            var dir = destDir.TrimEnd('/');
            for (int i = 0; i < items.Count; i++)
            {
                var (local, name) = items[i];
                job.Done = i;
                job.Current = name;
                job.Fraction = items.Count > 1 && total > 0 ? (double)done / total : null;
                FilesNotify();
                // Same name as the source: let adb place it inside the folder (a folder that is already there is merged).
                var leaf = Path.GetFileName(local.TrimEnd('\\', '/'));
                var target = string.Equals(leaf, name, StringComparison.Ordinal) ? dir + "/" : dir + "/" + name;
                var (code, output) = await RunAdbAsync(new[] { "push", local, target }, serial: serial, ct: ct);
                if (ct.IsCancellationRequested) return;
                if (code != 0)
                {
                    job.Failed = true;
                    ShowAdbError(T("tools.send.fail").Replace("{0}", name), output);
                    return;
                }
                done += sizes[i];
            }
            ShowInfo(InfoBarSeverity.Success, T("tools.sent"), TN("files.sent.d", items.Count));
        });
    }

    /// <summary>Copies or moves items inside the phone (cp / mv). Nothing goes through the computer.</summary>
    async Task<bool> FilesTransferJob(string serial, List<TransferItem> items, bool move, string destDir)
    {
        return await RunFilesJob(move ? "files.v.move" : "files.v.copy", items.Count, async job =>
        {
            var ct = job.Cts.Token;
            var dir = destDir.TrimEnd('/');
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var dest = dir + "/" + item.DestName;
                job.Done = i;
                job.Current = item.DestName;
                job.Fraction = items.Count > 1 ? (double)i / items.Count : null;
                FilesNotify();
                var cmd = (item.Replace ? "rm -rf " + ShQuote(dest) + " && " : "") + (move ? "mv " : "cp -r ") + ShQuote(item.Src) + " " + ShQuote(dest);
                var (code, output) = await PhoneShell(serial, cmd, ct, quiet: false);
                if (ct.IsCancellationRequested) return;
                if (code != 0)
                {
                    job.Failed = true;
                    ShowAdbError(T(move ? "files.move.fail" : "files.paste.fail").Replace("{0}", Leaf(item.Src)), output);
                    return;
                }
            }
            ShowInfo(InfoBarSeverity.Success, TN(move ? "files.moved" : "files.pasted", items.Count), "");
        });
    }

    /// <summary>"12 GB free of 64 GB". Each size is wrapped in LRM marks so "64 GB" keeps its order inside Arabic text.</summary>
    static string FreeText(long free, long total) =>
        T("files.free").Replace("{0}", LrM + FormatSize(free) + LrM).Replace("{1}", LrM + FormatSize(total) + LrM);

    /// <summary>A counted message: the ".one" text for a single item, else the plural text with the number.</summary>
    static string TN(string key, int n) => n == 1 ? T(key + ".one") : T(key).Replace("{0}", n.ToString());

    async Task<bool> FilesDeleteJob(string serial, List<FileEntry> items)
    {
        return await RunFilesJob("files.v.delete", items.Count, async job =>
        {
            var ct = job.Cts.Token;
            for (int i = 0; i < items.Count; i++)
            {
                job.Done = i;
                job.Current = items[i].Name;
                job.Fraction = items.Count > 1 ? (double)i / items.Count : null;
                FilesNotify();
                var (code, output) = await PhoneShell(serial, "rm -rf " + ShQuote(items[i].Full), ct, quiet: false);
                if (ct.IsCancellationRequested) return;
                if (code != 0)
                {
                    job.Failed = true;
                    ShowAdbError(T("files.del.fail").Replace("{0}", items[i].Name), output);
                    return;
                }
            }
            ShowInfo(InfoBarSeverity.Success, TN("files.deleted", items.Count), "");
        });
    }

    async Task<bool> FilesInstallJob(string serial, FileEntry f)
    {
        return await RunFilesJob("files.v.install", 1, async job =>
        {
            job.Current = f.Name;
            FilesNotify();
            var (code, output) = await PhoneShell(serial, "pm install -r " + ShQuote(f.Full), job.Cts.Token, quiet: false);
            if (job.Cts.IsCancellationRequested) return;
            if (code == 0 && output.Contains("Success", StringComparison.OrdinalIgnoreCase))
            {
                ShowInfo(InfoBarSeverity.Success, T("tools.installed"), T("tools.installed.d").Replace("{0}", f.Name));
                return;
            }
            job.Failed = true;
            var friendly = FriendlyInstallError(output);
            ShowInfo(InfoBarSeverity.Error, T("tools.install.fail"),
                friendly != null ? T(friendly) : LastLine(output) is { Length: > 0 } last ? last : T("tools.unknown"),
                T("msg.showlog"), () => Go("log"));
        });
    }

    /// <summary>Copies one file to a temporary folder and opens it. Programs are never started: they are shown in Explorer.</summary>
    async Task FilesOpenJob(string serial, FileEntry f, bool openWith)
    {
        await RunFilesJob("files.v.open", 1, async job =>
        {
            var ct = job.Cts.Token;
            job.Current = f.Name;
            FilesNotify();
            var dir = TempWork("open") + Path.DirectorySeparatorChar + Guid.NewGuid().ToString("N")[..8];
            Directory.CreateDirectory(dir);
            var local = Path.Combine(dir, SafeFileName(f.Name));
            var (code, output) = await RunAdbAsync(new[] { "pull", f.Full, local }, serial: serial, ct: ct);
            if (ct.IsCancellationRequested) return;
            if (code != 0)
            {
                job.Failed = true;
                ShowAdbError(T("files.open.fail").Replace("{0}", f.Name), output);
                return;
            }
            if (ProgramExt.Contains(Path.GetExtension(local)))
            {
                ShowInfo(InfoBarSeverity.Warning, T("files.exe"), T("files.exe.d"));
                Process.Start("explorer.exe", $"/select,\"{local}\"");
                return;
            }
            if (openWith) { OpenAsDialog(local); return; }
            try { Process.Start(new ProcessStartInfo(local) { UseShellExecute = true }); }
            catch { OpenAsDialog(local); } // no program is set for this type: let Windows ask
        });
    }

    static void OpenAsDialog(string local)
    {
        try { Process.Start("rundll32.exe", $"shell32.dll,OpenAs_RunDLL \"{local}\""); } catch { }
    }

    /// <summary>Copies phone items into a new temporary folder and returns them as files and folders (for Explorer's paste or drop).</summary>
    async Task<List<IStorageItem>> FilesRenderAsync(string serial, List<string> paths)
    {
        var dir = TempWork("clip") + Path.DirectorySeparatorChar + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(dir);
        var items = new List<IStorageItem>();
        foreach (var path in paths)
        {
            var (code, _) = await RunAdbAsync(new[] { "pull", path, dir }, serial: serial);
            if (code != 0) continue;
            var local = Path.Combine(dir, Leaf(path));
            if (File.Exists(local)) items.Add(await StorageFile.GetFileFromPathAsync(local));
            else if (Directory.Exists(local)) items.Add(await StorageFolder.GetFolderFromPathAsync(local));
        }
        return items;
    }
}
