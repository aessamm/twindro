using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Editing;
using Windows.Media.Transcoding;
using Windows.Storage;
using static Twindro.L;

namespace Twindro;

// Screen recorder with pause: scrcpy cannot pause, so a recording is a list of parts (one scrcpy
// process each) that are joined into one mp4 when the user stops.
public sealed partial class MainWindow
{
    enum RecState { Idle, Recording, Paused, Saving }

    RecState _rec = RecState.Idle;
    bool _recBusy;                          // a part is being stopped
    string _recKey = "", _recDir = "", _recStamp = "";
    readonly List<string> _recParts = new();
    Process? _recProc;
    DateTime _recPartStart;
    TimeSpan _recElapsed;                   // finished parts
    Microsoft.UI.Xaml.DispatcherTimer? _recTimer;
    Button? _rcShot, _rcRec, _rcPause, _rcStop;
    TextBlock? _rcTime;

    // =====================================================================  UI

    StackPanel RecorderRow()
    {
        var shot = IconButton("", T("tools.copyshot"));
        var rec = IconButton("", T("tools.recorder.rec"));
        var pause = IconButton("", T("tools.recorder.pause"));
        var stop = IconButton("", T("tools.recorder.stop"));
        shot.Click += async (_, _) => await RunToolAsync(shot, () => TakeScreenshotAsync(true));
        rec.Click += (_, _) => RecorderStart();
        pause.Click += async (_, _) => { if (_rec == RecState.Paused) RecorderResume(); else await RecorderPauseAsync(); };
        stop.Click += async (_, _) => await RecorderStopAsync();
        AutomationProperties.SetName(shot, T("tools.copyshot"));
        AutomationProperties.SetName(rec, T("tools.recorder.rec"));
        AutomationProperties.SetName(pause, T("tools.recorder.pause"));
        AutomationProperties.SetName(stop, T("tools.recorder.stop"));
        (_rcShot, _rcRec, _rcPause, _rcStop) = (shot, rec, pause, stop);
        _rcTime = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };

        var row = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        foreach (var b in new[] { shot, rec, pause, stop })
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            row.Children.Add(b);
        }
        MakeResponsiveGrid(row, w => w >= 720 ? 4 : w >= 360 ? 2 : 1);

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(row);
        panel.Children.Add(_rcTime);
        UpdateRecorderUi();
        return panel;
    }

    /// <summary>Refreshes the recorder buttons that currently exist (the card is rebuilt when pages change).</summary>
    void UpdateRecorderUi()
    {
        ApplyRecorderState(_rcShot, _rcRec, _rcPause, _rcStop, _rcTime);
        foreach (var w in _panels.Values)
            if (w.Ui is PanelUi u) { ApplyRecorderState(u.Copy, u.Rec, u.Pause, u.Stop, u.Time); w.Relayout(); }
    }

    /// <summary>Enables and labels one set of recorder buttons (the Home tools row or a side panel) for the current state.</summary>
    void ApplyRecorderState(Button? shot, Button? rec, Button? pause, Button? stop, TextBlock? time)
    {
        bool idle = _rec == RecState.Idle, paused = _rec == RecState.Paused, active = paused || _rec == RecState.Recording;
        bool busy = _recBusy || _rec == RecState.Saving;
        if (shot != null) shot.IsEnabled = _rec != RecState.Saving;
        if (rec != null) rec.IsEnabled = idle;
        if (stop != null) stop.IsEnabled = !busy && active;
        if (pause != null)
        {
            pause.IsEnabled = !busy && active;
            var key = paused ? "tools.recorder.resume" : "tools.recorder.pause";
            if (pause.Tag as string != key)
            {
                pause.Tag = key;
                var label = T(key);
                var icon = pause.Content as FontIcon ?? (FontIcon)((Grid)pause.Content).Children[0];
                icon.Glyph = paused ? "\uE768" : "\uE769";
                if (pause.Content is Grid g) ((TextBlock)g.Children[1]).Text = label;
                ToolTipService.SetToolTip(pause, label);
                AutomationProperties.SetName(pause, label);
            }
        }
        if (time != null)
        {
            time.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            var t = RecElapsed();
            var s = t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");
            time.Text = paused ? T("tools.recorder.paused") + " " + s : "● " + s;
        }
    }

    TimeSpan RecElapsed() => _recElapsed + (_rec == RecState.Recording && _recProc != null ? DateTime.UtcNow - _recPartStart : TimeSpan.Zero);

    // =====================================================================  actions

    /// <summary>key = the --serial of a phone other than the selected one (side panel).</summary>
    void RecorderStart(string? key = null)
    {
        if (_rec != RecState.Idle) return;
        var exe = ScrcpyExe();
        if (exe == null) return;
        if (key == null && SelectedDevice?.Status != "device")
        {
            ShowInfo(InfoBarSeverity.Warning, T("msg.nodevice"), T("msg.nodevice.d"), T("dev.howto"), () => Go("setup"));
            return;
        }
        _recKey = key ?? SelectedKey();
        _recStamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        _recDir = Path.Combine(Path.GetTempPath(), "Twindro-rec-" + Guid.NewGuid().ToString("N"));
        _recElapsed = TimeSpan.Zero;
        _recParts.Clear();
        try { Directory.CreateDirectory(_recDir); }
        catch (Exception ex) { Log("[error] " + ex.Message); ShowInfo(InfoBarSeverity.Error, T("tools.recorder.fail"), ex.Message); return; }
        _info.IsOpen = false;
        if (!StartPart(exe)) { RecorderReset(); return; }
        _rec = RecState.Recording;
        _recTimer ??= NewRecTimer();
        _recTimer.Start();
        UpdateRecorderUi();
    }

    Microsoft.UI.Xaml.DispatcherTimer NewRecTimer()
    {
        var t = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) => UpdateRecorderUi();
        return t;
    }

    void RecorderResume()
    {
        if (_rec != RecState.Paused || _recBusy) return;
        var exe = ScrcpyExe();
        if (exe == null || !StartPart(exe)) return;
        _rec = RecState.Recording;
        _recTimer ??= NewRecTimer();
        _recTimer.Start();
        _info.IsOpen = false;
        UpdateRecorderUi();
    }

    async Task RecorderPauseAsync()
    {
        if (_rec != RecState.Recording) return;
        await EndCurrentPartAsync();
        _rec = RecState.Paused;
        _recTimer?.Stop();
        UpdateRecorderUi();
    }

    async Task RecorderStopAsync()
    {
        if ((_rec != RecState.Recording && _rec != RecState.Paused) || _recBusy) return;
        await EndCurrentPartAsync();
        _rec = RecState.Saving;
        _recTimer?.Stop();
        UpdateRecorderUi();
        await RecorderSaveAsync();
    }

    /// <summary>Stops the running part cleanly (if any) and adds its time to the total.</summary>
    async Task EndCurrentPartAsync()
    {
        if (_recProc is not { } p) return;
        _recElapsed += DateTime.UtcNow - _recPartStart;
        _recProc = null; // tells the Exited handler that this stop was on purpose
        _recBusy = true;
        UpdateRecorderUi();
        try { await Task.Run(() => StopPart(p)); }
        finally { _recBusy = false; }
    }

    // =====================================================================  one part = one scrcpy process

    bool StartPart(string exe)
    {
        var path = Path.Combine(_recDir, $"part{_recParts.Count + 1}.mp4");
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            };
            var args = new List<string>();
            if (_recKey.Length > 0) args.Add("--serial=" + _recKey);
            args.AddRange(new[] { "--no-window", "--no-control", "--record=" + path });
            foreach (var a in args) psi.ArgumentList.Add(a);
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            string? lastError = null;
            void OnLine(string? line)
            {
                if (line == null) return;
                if (line.StartsWith("ERROR: ")) lastError = line[7..];
                Log(line);
            }
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.Exited += (_, _) =>
            {
                int code = -1;
                try { code = p.ExitCode; } catch { }
                Log($"[exit code {code}]");
                DispatcherQueue.TryEnqueue(() => OnPartExited(p, path, lastError));
            };
            Log("> scrcpy " + string.Join(" ", args.Select(Quote)));
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _recProc = p;
            _recPartStart = DateTime.UtcNow;
            _recParts.Add(path);
            return true;
        }
        catch (Exception ex)
        {
            Log("[error] " + ex.Message);
            ShowInfo(InfoBarSeverity.Error, T("tools.recorder.fail"), ex.Message);
            return false;
        }
    }

    static bool PartUsable(string path) => File.Exists(path) && new FileInfo(path).Length >= 1024;

    /// <summary>A part's scrcpy ended by itself (phone unplugged, error). Stops on purpose are ignored.</summary>
    void OnPartExited(Process p, string path, string? lastError)
    {
        if (_recProc != p) return;
        _recProc = null;
        _recElapsed += DateTime.UtcNow - _recPartStart;
        if (PartUsable(path))
        {
            _rec = RecState.Paused;
            ShowInfo(InfoBarSeverity.Warning, T("tools.recorder.lost"), T("tools.recorder.lost.d"));
        }
        else
        {
            _recParts.Remove(path);
            ShowInfo(InfoBarSeverity.Error, T("tools.recorder.fail"), lastError ?? T("msg.failed.d"), T("msg.showlog"), () => Go("log"));
            if (_recParts.Any(PartUsable)) _rec = RecState.Paused; else RecorderReset();
        }
        if (_rec != RecState.Recording) _recTimer?.Stop();
        UpdateRecorderUi();
    }

    /// <summary>
    /// Killing scrcpy would corrupt the mp4. Killing its adb child (the "app_process" shell) makes scrcpy
    /// finish the file and exit on its own. Blocking; up to ~8 s.
    /// </summary>
    void StopPart(Process p)
    {
        try
        {
            for (int i = 0; i < 15 && !p.HasExited && !KillChildAdb(p.Id); i++) Thread.Sleep(100); // the child may not exist yet
            if (p.WaitForExit(6000)) return;
            Log("[warning] scrcpy did not finish by itself, killing it");
            p.Kill(true);
        }
        catch (Exception ex) { Log("[error] " + ex.Message); }
    }

    static bool KillChildAdb(int parentPid)
    {
        bool killed = false;
        var snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == (IntPtr)(-1)) return false;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
            {
                if (e.th32ParentProcessID != (uint)parentPid || !e.szExeFile.Equals("adb.exe", StringComparison.OrdinalIgnoreCase)) continue;
                try { Process.GetProcessById((int)e.th32ProcessID).Kill(); killed = true; } catch { }
            }
        }
        finally { CloseHandle(snap); }
        return killed;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public UIntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    // =====================================================================  saving

    void RecorderReset()
    {
        _rec = RecState.Idle;
        _recTimer?.Stop();
        _recParts.Clear();
        _recElapsed = TimeSpan.Zero;
        try { if (_recDir.Length > 0) Directory.Delete(_recDir, true); } catch { }
        UpdateRecorderUi();
    }

    async Task RecorderSaveAsync()
    {
        var parts = _recParts.Where(PartUsable).ToList();
        if (parts.Count == 0)
        {
            ShowInfo(InfoBarSeverity.Error, T("tools.recorder.empty"), "");
            RecorderReset();
            return;
        }
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        var final = Path.Combine(videos, "Twindro-" + _recStamp + ".mp4");
        try
        {
            Directory.CreateDirectory(videos);
            if (parts.Count == 1) File.Move(parts[0], final);
            else
            {
                ShowInfo(InfoBarSeverity.Informational, T("tools.recorder.saving").Replace("{0}", "0"), "");
                final = await JoinPartsAsync(parts, videos, Path.GetFileName(final));
            }
            ShowInfo(InfoBarSeverity.Success, T("tools.recorder.saved"), final, T("msg.openfolder"),
                () => Process.Start("explorer.exe", $"/select,\"{final}\""));
            RecorderReset();
        }
        catch (Exception ex)
        {
            Log("[error] " + ex.Message);
            try
            {
                for (int i = 0; i < parts.Count; i++)
                    File.Move(parts[i], Path.Combine(videos, $"Twindro-{_recStamp}-part{i + 1}.mp4"));
            }
            catch (Exception ex2) { Log("[error] " + ex2.Message); }
            ShowInfo(InfoBarSeverity.Error, T("tools.recorder.joinfail"), T("tools.recorder.joinfail.d"), T("msg.openfolder"), () => OpenFolder(videos));
            RecorderReset();
        }
    }

    /// <summary>Joins the parts in order (keeps audio; re-encodes, so it takes a while) and returns the file path.</summary>
    async Task<string> JoinPartsAsync(List<string> parts, string folder, string name)
    {
        var comp = new MediaComposition();
        foreach (var f in parts)
            comp.Clips.Add(await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(f)));
        var file = await (await StorageFolder.GetFolderFromPathAsync(folder)).CreateFileAsync(name, CreationCollisionOption.GenerateUniqueName);
        try
        {
            var op = comp.RenderToFileAsync(file, MediaTrimmingPreference.Precise);
            op.Progress = (_, pct) => DispatcherQueue.TryEnqueue(() =>
                ShowInfo(InfoBarSeverity.Informational, T("tools.recorder.saving").Replace("{0}", ((int)pct).ToString()), ""));
            var reason = await op;
            if (reason != TranscodeFailureReason.None) throw new InvalidOperationException("Render failed: " + reason);
        }
        catch
        {
            try { await file.DeleteAsync(); } catch { }
            throw;
        }
        return file.Path;
    }

    // =====================================================================  exit

    /// <summary>Window is closing: stop the running part cleanly and keep the video (parts are not joined, that takes too long).</summary>
    void RecorderShutdown()
    {
        _recTimer?.Stop();
        if (_rec == RecState.Idle) return; // Saving too: an unfinished join must not leave the parts in Temp
        if (_recProc is { } p) { _recProc = null; StopPart(p); }
        try
        {
            var parts = _recParts.Where(PartUsable).ToList();
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            Directory.CreateDirectory(videos);
            if (parts.Count == 1) File.Move(parts[0], Path.Combine(videos, "Twindro-" + _recStamp + ".mp4"));
            else
                for (int i = 0; i < parts.Count; i++)
                    File.Move(parts[i], Path.Combine(videos, $"Twindro-{_recStamp}-part{i + 1}.mp4"));
            Directory.Delete(_recDir, true);
        }
        catch (Exception ex) { Log("[error] " + ex.Message); }
    }
}
