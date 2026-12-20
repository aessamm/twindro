using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using static Twindro.L;

namespace Twindro;

// "Phone tools" on Home (screenshot, send files, install an app) and the shared adb helpers.
public sealed partial class MainWindow
{
    // =====================================================================  adb helpers

    ProcessStartInfo AdbStartInfo(IEnumerable<string> args, bool forDevice, bool utf8, string? serial = null)
    {
        var psi = new ProcessStartInfo(AdbPath())
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        if (utf8) { psi.StandardOutputEncoding = Encoding.UTF8; psi.StandardErrorEncoding = Encoding.UTF8; }
        var target = serial ?? _serial;
        if (forDevice && target.Length > 0) { psi.ArgumentList.Add("-s"); psi.ArgumentList.Add(target); }
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>Runs adb and returns its exit code with stdout and stderr together. Never throws. quiet = leave the log alone (background polls); serial = a phone other than the selected one; ct = cancelling kills adb and returns code -2.</summary>
    async Task<(int Code, string Output)> RunAdbAsync(IEnumerable<string> args, bool forDevice = true, bool quiet = false, string? serial = null, CancellationToken ct = default)
    {
        var list = args.ToList();
        try
        {
            var psi = AdbStartInfo(list, forDevice, utf8: true, serial);
            if (!quiet) Log("> adb " + string.Join(" ", psi.ArgumentList.Select(Quote)));
            var sb = new StringBuilder();
            using var p = new Process { StartInfo = psi };
            void OnLine(string? line)
            {
                if (line == null) return;
                lock (sb) sb.AppendLine(line);
            }
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            try { await p.WaitForExitAsync(ct); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return (-2, "Cancelled");
            }
            string output;
            lock (sb) output = sb.ToString().TrimEnd();
            // Device polls would flood the log every 2 s.
            bool poll = list.Count > 0 && list[0] == "devices";
            if (!quiet && output.Length > 0 && (p.ExitCode != 0 || !poll)) Log(output);
            return (p.ExitCode, output);
        }
        catch (Exception ex)
        {
            if (!quiet) Log("[adb] " + ex.Message);
            return (-1, ex.Message);
        }
    }

    /// <summary>Runs adb and returns its raw stdout bytes (for binary output such as screencap); null on failure.</summary>
    async Task<byte[]?> RunAdbBytesAsync(IEnumerable<string> args, string? serial = null)
    {
        try
        {
            var psi = AdbStartInfo(args, forDevice: true, utf8: false, serial);
            Log("> adb " + string.Join(" ", psi.ArgumentList.Select(Quote)));
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            var ms = new MemoryStream();
            await p.StandardOutput.BaseStream.CopyToAsync(ms);
            await p.WaitForExitAsync();
            var errText = (await err).Trim();
            if (p.ExitCode != 0)
            {
                Log(errText.Length > 0 ? errText : $"[adb] exit code {p.ExitCode}");
                return null;
            }
            return ms.ToArray();
        }
        catch (Exception ex)
        {
            Log("[adb] " + ex.Message);
            return null;
        }
    }

    static string LastLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";

    // =====================================================================  card

    Border ToolsCard()
    {
        var shot = IconButton("", T("tools.shot"));
        var send = IconButton("", T("tools.send"));
        var install = IconButton("", T("tools.install"));
        var rec = IconButton("", T("tools.rec"));
        shot.Click += async (_, _) => await RunToolAsync(shot, () => TakeScreenshotAsync(false));
        send.Click += async (_, _) => await RunToolAsync(send, SendFilesAsync);
        install.Click += async (_, _) => await RunToolAsync(install, InstallApkAsync);
        rec.Click += (_, _) => OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));

        var row = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        foreach (var b in new[] { shot, send, install, rec })
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            row.Children.Add(b);
        }
        MakeResponsiveGrid(row, w => w >= 720 ? 4 : w >= 360 ? 2 : 1);

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Tx(T("tools.title"), "BodyStrongTextBlockStyle"));
        body.Children.Add(row);
        body.Children.Add(RecorderRow());
        body.Children.Add(Tx(T("tools.tip"), "Secondary"));
        return new Border { Style = St("Card"), Child = body };
    }

    /// <summary>Disables the button while its job runs.</summary>
    static async Task RunToolAsync(Button b, Func<Task> job)
    {
        b.IsEnabled = false;
        try { await job(); }
        catch { /* each job reports its own problems */ }
        finally { b.IsEnabled = true; }
    }

    static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start("explorer.exe", $"\"{folder}\"");
        }
        catch { }
    }

    FileOpenPicker NewOpenPicker(string filter)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        picker.FileTypeFilter.Add(filter);
        return picker;
    }

    // =====================================================================  jobs

    /// <summary>Takes a screenshot and saves it to Pictures\Twindro; copy = also puts it on the clipboard; serial = a phone other than the selected one.</summary>
    async Task TakeScreenshotAsync(bool copy, string? serial = null)
    {
        var bytes = await RunAdbBytesAsync(new[] { "exec-out", "screencap", "-p" }, serial);
        byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        if (bytes == null || bytes.Length <= sig.Length || !bytes.AsSpan(0, sig.Length).SequenceEqual(sig))
        {
            ShowInfo(InfoBarSeverity.Error, T("tools.shot.fail"), T("tools.shot.fail.d"), T("msg.showlog"), () => Go("log"));
            return;
        }
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Twindro");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "Twindro-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
            await File.WriteAllBytesAsync(path, bytes);
            if (copy) await CopyImageToClipboardAsync(bytes); // on the UI thread: the awaits above resume there
            ShowInfo(InfoBarSeverity.Success, T(copy ? "tools.copyshot.ok" : "tools.shot.ok"), path, T("msg.openfolder"),
                () => Process.Start("explorer.exe", $"/select,\"{path}\""));
        }
        catch (Exception ex)
        {
            Log("[error] " + ex.Message);
            ShowInfo(InfoBarSeverity.Error, T("tools.shot.fail"), ex.Message);
        }
    }

    static async Task CopyImageToClipboardAsync(byte[] png)
    {
        var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var writer = new Windows.Storage.Streams.DataWriter(stream);
        writer.WriteBytes(png);
        await writer.StoreAsync();
        writer.DetachStream();
        stream.Seek(0);
        var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
        pkg.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
        Windows.ApplicationModel.DataTransfer.Clipboard.Flush(); // keeps the image after Twindro closes
    }

    async Task SendFilesAsync()
    {
        var files = await NewOpenPicker("*").PickMultipleFilesAsync();
        if (files == null || files.Count == 0) return;
        int n = files.Count;
        ShowInfo(InfoBarSeverity.Informational, T("tools.sending").Replace("{0}", n.ToString()), "");
        foreach (var f in files)
        {
            var (code, output) = await RunAdbAsync(new[] { "push", f.Path, "/sdcard/Download/" });
            if (code != 0)
            {
                var last = LastLine(output);
                ShowInfo(InfoBarSeverity.Error, T("tools.send.fail").Replace("{0}", f.Name),
                    last.Length > 0 ? last : T("tools.unknown"), T("msg.showlog"), () => Go("log"));
                return;
            }
        }
        ShowInfo(InfoBarSeverity.Success, T("tools.sent"), T("tools.sent.d").Replace("{0}", n.ToString()));
    }

    async Task InstallApkAsync()
    {
        var file = await NewOpenPicker(".apk").PickSingleFileAsync();
        if (file == null) return;
        ShowInfo(InfoBarSeverity.Informational, T("tools.installing"), file.Name);
        var (code, output) = await RunAdbAsync(new[] { "install", "-r", file.Path });
        if (code == 0 && output.Contains("Success", StringComparison.OrdinalIgnoreCase))
            ShowInfo(InfoBarSeverity.Success, T("tools.installed"), T("tools.installed.d").Replace("{0}", file.Name));
        else
        {
            var last = LastLine(output);
            var friendly = FriendlyInstallError(output);
            ShowInfo(InfoBarSeverity.Error, T("tools.install.fail"),
                friendly != null ? T(friendly) : last.Length > 0 ? last : T("tools.unknown"),
                T("msg.showlog"), () => Go("log"));
        }
    }

    /// <summary>L key of a plain message for a known adb / PackageManager install error; null when unknown.</summary>
    static string? FriendlyInstallError(string output)
    {
        bool Has(string s) => output.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("INSUFFICIENT_STORAGE")) return "tools.install.err.space";
        if (Has("VERSION_DOWNGRADE")) return "tools.install.err.downgrade";
        if (Has("UPDATE_INCOMPATIBLE") || Has("SIGNATURES_DO_NOT_MATCH")) return "tools.install.err.signature";
        if (Has("OLDER_SDK")) return "tools.install.err.sdk";
        if (Has("NO_MATCHING_ABIS")) return "tools.install.err.abi";
        if (Has("USER_RESTRICTED") || Has("Install canceled by user")) return "tools.install.err.blocked";
        if (Has("ALREADY_EXISTS") || Has("DUPLICATE_PACKAGE")) return "tools.install.err.exists";
        if (Has("INSTALL_PARSE_FAILED") || Has("INVALID_APK")) return "tools.install.err.invalid";
        return null;
    }
}
