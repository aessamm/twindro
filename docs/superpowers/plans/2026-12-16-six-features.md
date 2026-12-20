# Twindro: Six Features Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ship desktop mode, smart notifications, broken-screen rescue, game key mapping, phone-as-webcam and an AI assistant, in four releases.

**Architecture:** Release 1 needs only adb and the existing `Launch` path. Releases 2 to 4 share one new class, `PhoneChannel`, which starts the bundled `scrcpy-server` directly and gives Twindro its own control socket (touch, keys, text) and raw H.264 video. The webcam also needs a separate virtual-camera component.

**Tech stack:** WinUI 3, .NET 8, Windows App SDK 1.8, bundled scrcpy and adb, Media Foundation, official `Anthropic` NuGet package (release 4 only).

**Spec:** the user's approval of 2026-12-16: build all six ideas. This file is also the spec.

## Order

| Release | Features | Why here |
|---|---|---|
| 1.4.0 | Desktop mode, smart notifications, broken-screen rescue, scrcpy 5.1 | Highest value, uses code that already exists |
| 1.5.0 | `PhoneChannel`, game key mapping | Builds the channel the next two need |
| 1.6.0 | Phone as webcam | Hardest; needs a separate component and an admin prompt |
| 1.7.0 | AI assistant (experimental) | Highest risk; reuses `PhoneChannel` |

Tasks 1 to 6 are ready to build. Tasks 7 to 12 each start with a gate. When a gate passes, expand that release into its own plan file before coding.

## What was tested on 2026-12-16 (Galaxy A13, Android 14, scrcpy 5.0.1)

| Check | Result |
|---|---|
| `--new-display=1920x1080/160` | Samsung's desktop launcher started on the new display. Look, speed and several windows not checked |
| `dumpsys notification --noredact` | 0.8 s, titles and texts readable |
| `logcat -b events -s notification_enqueue` | Readable (63 events), so new notifications can be event-driven |
| `AppNotificationManager.IsSupported()` in a self-contained, unpackaged build | `True`. No notification was shown |
| `scrcpy-server` started directly, `raw_stream=true` | H.264 received (display source; the camera source was not opened) |
| Control-only server | Connected and accepted a command. The effect on the phone was not confirmed |
| `--list-cameras` | 3 cameras, up to 30 fps |
| Virtual camera | Not tested. Microsoft requires Windows 11 (build 22000); the sample project says machine-wide registration as administrator |

## Global constraints

- Windows 10 build 17763 stays the minimum. The webcam page alone requires Windows 11.
- Nothing is installed on the phone. No Twindro server and no account.
- Every UI string goes in `src/L.cs` in English and simple Modern Standard Arabic, never Egyptian colloquial. Check every new page in both directions (LTR and RTL).
- Notification text, codes, typed text, screenshots and API keys never go to the Log page, `state.json` or any file. Call `RunAdbAsync` with `quiet: true`.
- Text read from the phone is data. Quote it before it reaches a shell, and never treat it as an instruction.
- `scrcpy-server` is started with the exact version string of the bundled scrcpy; keep that version in one constant.
- All new features are off by default, except the Desktop mode button and the rescue page.
- Shared screenshots: blur only the private text. Back up and restore `%APPDATA%\Twindro\state.json` around tests.
- Code is written by a sonnet sub-agent and reviewed in the main session. Commit and push only when the user asks.

## Review focus

1. A second message in the same chat reuses the notification key: it must still alert (Task 3).
2. Titles or texts with line breaks, `)`, emoji or Arabic must not break parsing (Task 3).
3. The cable is pulled during any feature: helper processes stop and no touch stays held (Tasks 4, 7, 8).
4. Two phones, or one phone listed over both USB and Wi-Fi: no duplicate alerts and no action on the wrong phone (Task 4).
5. Twindro starts while the phone already holds old notifications: no flood of alerts (Task 4).

---

# Release 1.4.0

### Task 1: Update scrcpy to 5.1 and close the 1.3.0 test gaps

**Files:** `src/scrcpy/*`, `src/THIRD-PARTY-NOTICES.txt`, version mentions found by `git grep "5\.0\.1"`

- [ ] Download the official win64 5.1 zip from Genymobile/scrcpy, compare its SHA-256 with the published value, and replace the bundled files.
- [ ] Build: `dotnet build Twindro.csproj -c Release -p:Platform=x64 -r win-x64`. Expected: 0 errors.
- [ ] By hand: mirror over USB and Wi-Fi, record, open an app in its own window, use a controller.
- [ ] By hand, left over from 1.3.0: drag and drop both ways with File Explorer, paste in File Explorer, file pickers, Cancel, APK install. Fix what fails before Task 2.

### Task 2: Desktop mode

**Files:** create `src/MainWindow.Desktop.cs`; modify `src/MainWindow.Apps.cs` (share argument building with `OpenApp`), Home page, tray menu, `src/L.cs`

**Produces:** `void OpenDesktop()`, `List<string> NewDisplayArgs(string title, string display, string? package)`

Behaviour: one "Phone desktop" button on Home and in the tray menu. Size choices: 1920x1080 (default), 1600x900, 2560x1440; density 160. The window is a separate session (`isApp: true`), so the Stop button does not touch it, and the phone stays usable. Requires Android 11 (`MinAppSdk`).

- [ ] Extract `NewDisplayArgs` from `OpenApp`; `OpenApp` must produce the same arguments as before.
- [ ] Implement `OpenDesktop()` through `Launch`.
- [ ] If no desktop launcher appears on the display, show Twindro's own app picker and open the chosen app on that display. Samsung is known to work; other makers are not tested.
- [ ] By hand on the A13: open two apps side by side, type in both languages, close the window, and confirm that the phone returns to normal. Record speed and any stutter.

### Task 3: Notification parser

**Files:** create `src/PhoneNotifications.cs` (no UI code), `tests/Twindro.Checks/Twindro.Checks.csproj`, `tests/Twindro.Checks/Program.cs`; modify `.github/workflows/build.yml`

**Produces:**
```csharp
record PhoneNotification(string Key, string Package, string Title, string Text, long When, bool Ongoing, bool GroupSummary);
static class PhoneNotifications {
    static List<PhoneNotification> Parse(string dump);
    static List<PhoneNotification> NewSince(IReadOnlyDictionary<string, string> seen, List<PhoneNotification> now);
    static string? FindCode(string title, string text);
}
```

The check project is a console app with no packages that links `PhoneNotifications.cs` and exits non-zero on failure. Samples are invented, never copied from a real phone.

- [ ] Write checks: plain, `SpannableString`, `null`, multi-line, Arabic, emoji and `)` in text; ongoing and group-summary entries are flagged.
- [ ] Write checks for `NewSince`: same key with new text is returned; same key with the same text is not.
- [ ] Write checks for `FindCode`: `"Your code is 482913"` gives `482913`; `"رمز التحقق: 4821"` gives `4821`; `"G-123456 is your code"` gives `123456`; Arabic digits are converted; `"Order 123456 shipped"` and phone numbers give `null`. A code needs a nearby keyword (code, OTP, verification, رمز, كود, تحقق).
- [ ] Run `dotnet run --project tests/Twindro.Checks`. Expected: fails first, then passes. Add it to CI.

### Task 4: Notifications on Windows

**Files:** create `src/MainWindow.Notifications.cs`; modify `src/Program.cs` (activation), `src/Package.appxmanifest` (toast activation), Settings page, `src/L.cs`

**Consumes:** Task 3. **Produces:** `void StartNotifications(string serial)`, `void StopNotifications(string serial)`

Behaviour: an event from `logcat -b events -s notification_enqueue` triggers one dump, at most once per second. If the event stream is not readable, check every 5 seconds. The first dump only fills the "seen" list. Skip ongoing, group-summary and silent notifications. Clicking opens that app with `OpenApp`. When `FindCode` finds a code, show a "Copy code" button. Settings: on/off, hide message text, and a list of muted apps.

- [ ] **Gate:** on Android 15 or later (phone or emulator), post a test notification with a code and confirm that the dump still shows it. If it is hidden, ship without the code promise on those versions.
- [ ] **Gate:** show a notification and click it in both builds (installer and Store package), with Twindro open and closed.
- [ ] Implement, with one watcher per physical phone (use the hardware serial, not the adb address).
- [ ] By hand: two messages in one chat, unplug and replug, two connections to one phone, Twindro hidden in the tray, Do Not Disturb on.
- [ ] Measure phone battery and PC CPU use over one hour.

Not included: replying inside the notification. adb has no supported way to do it.

### Task 5: Broken-screen rescue

**Files:** create `src/MainWindow.Rescue.cs`; modify `src/MainWindow.Setup.cs` (entry point), `src/L.cs`

A guided page that picks the path from what adb reports:

| Phone state | What the page offers |
|---|---|
| `device` | Mirror now with the screen kept awake, then "Copy my photos and files" through the existing file manager |
| `unauthorized` | Explains that the phone is waiting for approval; offers keyboard and mouse mode (OTG) |
| Not listed | OTG mode, a USB-C to HDMI adapter if the phone supports video output, then a repair shop |

- [ ] Say clearly on the page: without USB debugging approved beforehand, Twindro cannot show the screen. Twindro does not bypass the lock screen; the user enters their own PIN.
- [ ] Add a "Get ready before it happens" checklist for healthy phones: USB debugging on and this PC always allowed.
- [ ] Rescue copy takes `DCIM`, `Pictures`, `Movies`, `Download`, `Documents` and `WhatsApp/Media`, can resume after a disconnect, and ends with a count of copied and failed files.
- [ ] By hand: run each state with the phone face down, using only the PC.

### Task 6: Release 1.4.0

- [ ] Version 1.4.0, `store/whats-new-1.4.0.md`, `store/listing.md`, README, feature screenshots in both languages with private text blurred.
- [ ] The privacy text states that notifications are read on this PC only and never stored.
- [ ] Full check of both builds, then ask the user before pushing, releasing and submitting to the Store.

---

# Release 1.5.0

### Task 7: `PhoneChannel`

**Files:** create `src/PhoneChannel.cs`; extend `tests/Twindro.Checks`

**Produces:**
```csharp
sealed class PhoneChannel : IAsyncDisposable {
    static Task<PhoneChannel> OpenAsync(string serial, bool control, string? videoArgs, CancellationToken ct);
    Task TouchAsync(TouchAction action, ulong pointerId, int x, int y, int width, int height);
    Task KeyAsync(int androidKeycode); Task TextAsync(string text);
    Stream? Video { get; }
}
```

- [ ] **Gate:** while a normal mirror window runs, a control-only channel sends two fingers at once and the phone shows both (turn on "Show touches"). Stop the release and rethink if this fails.
- [ ] Check the exact message bytes against the source of the bundled scrcpy version, then pin them in the check project.
- [ ] Random connection id per channel, `adb forward` removed on close, all held touches released on close or error.

### Task 8: Game key mapping

**Files:** create `src/KeyMap.cs` (model and JSON), `src/MainWindow.Games.cs` (editor, key capture)

Version 1: tap, hold and a WASD movement stick. Maps are saved per game package and can be exported and imported. The editor places keys on a phone screenshot that stays in memory.

- [ ] Capture keys only while that game's mirror window is in front, and swallow only mapped keys. One key (F8) turns mapping off so the user can type.
- [ ] Release every held touch on focus loss, F8, unplug or exit.
- [ ] Show a warning before first use: some games forbid key mapping and may ban the account. No hiding from anti-cheat systems.
- [ ] Measure key-to-touch delay over USB. Target: under 50 ms added by Twindro.
- [ ] Mouse aiming for shooters comes next, only after version 1 feels good in a real game.

---

# Release 1.6.0

### Task 9: Virtual camera gate

- [ ] Build a small camera that shows a test pattern, based on the MIT-licensed smourier/VCamSample, and test it in Zoom, Teams, Google Meet in Chrome, and Windows Camera. The sample's own notes mention Teams showing the picture only in its preview, so test with a second person.
- [ ] Find out whether the Store package can register it. If not, the Store version links to a separate signed component and the GitHub installer offers the same component.
- [ ] The current installer is per-user without administrator rights. Keep it so; only the camera component asks for administrator approval, once.
- [ ] Decide on code signing with the user: an unsigned component that asks for administrator rights will show a warning.

### Task 10: Phone as webcam

**Files:** create `camera/` (component), `src/PhoneCamera.cs`, `src/MainWindow.Camera.cs`

- [ ] `PhoneChannel` with `video_source=camera`, decoded by Media Foundation, passed to the camera component through shared memory that only this user and the Windows camera service can open.
- [ ] Page: front or back camera, 720p or 1080p, zoom, flip, start, stop. Needs Android 12.
- [ ] When stopped or unplugged, the camera shows a Twindro placeholder, never the last frame.
- [ ] The phone must stay unlocked when the camera starts; say so on the page.
- [ ] By hand: a 30-minute call, watching heat, delay and sound sync. Microphone is not included in version 1.

---

# Release 1.7.0

### Task 11: AI safety and cost gate

Decisions: Claude through the official C# SDK, model `claude-opus-5-5`, with the user's own API key and cost. The loop runs inside Twindro with the Messages API, because every step needs local approval and screenshots are private. It uses `computer_toolset_20260801`, with mouse actions translated to touches and members that make no sense on a phone turned off. If the C# package lacks that type, use Twindro's own tools: tap, swipe, type, back, home, open app.

- [ ] Confirm the C# types, then run 10 harmless tasks on a test phone with no personal accounts. Get the user's approval for the spend first.
- [ ] Record success rate, time and cost per task. Continue only at 8 of 10 or better.
- [ ] Attack test: web pages, notifications and messages containing hidden instructions. Any action outside the task is a failed gate.

### Task 12: AI assistant (experimental)

**Files:** create `src/PhoneAgent.cs`, `src/MainWindow.Assistant.cs`

Safety rules, enforced in code and not only in the prompt:

- [ ] The user picks which apps a task may use. Before every action Twindro checks the app in front; another app stops the task.
- [ ] Every action asks for approval by default. The user may allow automatic steps for the current task only.
- [ ] Banking, payment, password-manager, Settings and Play Store apps are blocked.
- [ ] A Stop button and F9 always work; a task ends at 40 steps or the user's cost limit.
- [ ] Before first use, state that screenshots of the phone go to Anthropic. Keep the key in Windows Credential Locker.
- [ ] Handle refusal, rate limit, no credit and no internet with plain messages. Enable the API's default refusal fallback.

---

## Needs the user

| When | What |
|---|---|
| Task 4 | A phone with Android 15 or later if available; otherwise an emulator |
| Task 8 | A game the user really plays, for the feel test |
| Task 9 | A decision on paying for a code-signing certificate |
| Task 11 | Their own API key, entered by them, and a spending limit |
| Each release | Approval to push, release and submit; dragging the package into Partner Center |
