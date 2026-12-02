# Twindro

Twindro is a free Windows desktop app that shows your Android phone's screen on your computer and lets you control it with the mouse and keyboard. It is a graphical front end for [scrcpy](https://github.com/Genymobile/scrcpy): you pick what you want from simple switches and lists instead of typing command-line flags. The interface is available in English and Arabic (with right-to-left layout) and follows Windows light or dark mode.

![Twindro home page: connected phone, what to do, and quick settings](design/screenshots/home-en.png)

*More: [About page](design/screenshots/about-twindro.png) · [Arabic UI](design/screenshots/about-ar.png)*

## Features

- Show the phone screen, use the phone camera, or play the phone's sound only.
- Control the phone with the computer's mouse and keyboard, or switch control off to only watch.
- Quick settings on the Home page: picture quality, sound, control, turning off the phone's own screen, keeping the phone awake, showing touches, keeping the window on top, starting in full screen.
- **All options**: every scrcpy option, grouped by topic (connection, picture, sound, camera, virtual screen and apps, input, phone behaviour, window, recording, advanced), with search.
- Pin any option to the Home page with one click, so the options you use most are always at hand.
- Record a video of the phone; the file is saved in your Videos folder.
- Connect over Wi-Fi without a cable (plug in once, press Start, then unplug).
- A "Command & log" page that shows the exact scrcpy command Twindro runs, and can ask the phone for displays, cameras, camera sizes, encoders and installed apps.
- English and Arabic interface, light, dark or "same as Windows" appearance.
- About page with the bundled component licences and a built-in updater that checks GitHub Releases.
- scrcpy 5.0.1 is bundled, so there is nothing else to install. You can point Twindro at another scrcpy copy in Settings.

## Requirements

- Windows 10 version 1809 (build 17763) or later, 64-bit.
- An Android phone and a USB cable (or the same Wi-Fi network for wireless use).
- **USB debugging** turned on, on the phone:
  1. Open *Settings > About phone* and tap *Build number* seven times to unlock Developer options (the exact path varies by phone).
  2. Open *Settings > Developer options* and turn on *USB debugging*.
  3. Connect the phone by USB and accept the "Allow USB debugging" prompt on the phone.
- Some features need a newer Android: phone sound needs Android 11 or later, and the phone camera needs Android 12 or later.

## Install

1. Download the latest installer, `Twindro-Setup-<version>.exe`, from [GitHub Releases](https://github.com/aessamm/twindro/releases).
2. Run it and follow the steps. The installer is available in English and Arabic.

The installer is currently **not code-signed**, so Windows SmartScreen may show a warning. Choose **More info**, then **Run anyway**.

A Microsoft Store version has been submitted and is in certification. Once it is approved, it will be available from the Store without the SmartScreen warning.

## Build from source

You need Windows 10/11 x64 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
cd src
dotnet build -c Release
```

The build output is under `src\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64`.

To build the installer, install [Inno Setup 6](https://jrsoftware.org/isdl.php) and run this from PowerShell 7 or later:

```powershell
installer\make-installer.ps1
```

It builds the app in Release mode, compiles `installer\Twindro.iss`, and writes `Twindro-Setup-<version>.exe` to `dist\`.

## Third-party components

Twindro bundles an unmodified copy of the official scrcpy release for Windows (v5.0.1) in `src\scrcpy\`, together with the components that release ships. The full notice is in [`src/THIRD-PARTY-NOTICES.txt`](src/THIRD-PARTY-NOTICES.txt).

| Component | Licence |
| --- | --- |
| [scrcpy](https://github.com/Genymobile/scrcpy) (Genymobile, Romain Vimont) | Apache License 2.0 |
| adb (Android Debug Bridge), AdbWinApi.dll, AdbWinUsbApi.dll (The Android Open Source Project) | Apache License 2.0 |
| [SDL](https://www.libsdl.org) 3 (Sam Lantinga) | zlib licence |
| [FFmpeg](https://ffmpeg.org) libraries (avcodec, avformat, avutil, swresample) | GNU LGPL 2.1 or later |
| [libusb](https://libusb.info) | GNU LGPL 2.1 |

The LGPL libraries are separate DLL files that you may replace with your own builds. The scrcpy licence text is in `src\scrcpy\LICENSE.txt`.

## Disclaimer

Twindro is an independent project. It is not affiliated with, endorsed by or sponsored by Genymobile or the scrcpy authors. "Android" is a trademark of Google LLC.

## Privacy

Twindro collects no personal data. The only internet connection it makes is the update check against this repository's GitHub releases, which you can turn off. See the [privacy policy](PRIVACY.md).

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

Status: the application to the SignPath Foundation is pending, so the current GitHub installer is not signed yet. This section describes how signing works once it is approved.

- Releases are built from this repository by the [GitHub Actions workflow](.github/workflows/build.yml) on GitHub-hosted runners. Only Twindro's own files and the installer are signed; bundled third-party files are included unmodified.
- Committers and reviewers: [Ahmed Essam Elhabiby](https://github.com/aessamm)
- Approvers: [Ahmed Essam Elhabiby](https://github.com/aessamm)
- Privacy policy: [PRIVACY.md](PRIVACY.md)

## License

Twindro's own code is released under the [MIT License](LICENSE). The bundled third-party components keep their own licences, listed above and in [`src/THIRD-PARTY-NOTICES.txt`](src/THIRD-PARTY-NOTICES.txt).

Developer: Ahmed Essam Elhabiby.

---

<div dir="rtl" lang="ar">

## تويندرو (بالعربية)

تويندرو (Twindro) تطبيق مجاني لنظام ويندوز يعرض شاشة هاتف أندرويد على الكمبيوتر ويتيح لك التحكم فيه بالفأرة ولوحة المفاتيح. هو واجهة رسومية لأداة [scrcpy](https://github.com/Genymobile/scrcpy)، فتختار ما تريده من مفاتيح وقوائم بسيطة بدل كتابة الأوامر. واجهة التطبيق متوفرة بالعربية والإنجليزية، وتدعم المظهر الفاتح والداكن.

### المزايا

- عرض شاشة الهاتف، أو استخدام كاميرا الهاتف، أو تشغيل صوت الهاتف فقط.
- التحكم في الهاتف بالفأرة ولوحة المفاتيح، أو إيقاف التحكم للمشاهدة فقط.
- إعدادات سريعة في الصفحة الرئيسية: جودة الصورة، والصوت، وإطفاء شاشة الهاتف نفسه، وإبقاء الهاتف مستيقظًا، وإظهار اللمسات، وغير ذلك.
- صفحة «كل الخيارات» تضم كل خيارات scrcpy مرتّبة حسب الموضوع مع خانة بحث.
- يمكنك تثبيت أي خيار في الصفحة الرئيسية بنقرة واحدة.
- تسجيل فيديو للهاتف، ويُحفظ الملف في مجلد Videos.
- الاتصال بدون كابل عبر Wi‑Fi.
- صفحة «الأمر والسجل» تعرض الأمر الذي ينفّذه التطبيق بالضبط.
- صفحة «حول» تعرض تراخيص المكوّنات المضمَّنة، ومعها أداة تحديث تفحص إصدارات GitHub.
- يتضمن التطبيق scrcpy الإصدار 5.0.1، فلا تحتاج إلى تثبيت أي شيء آخر.

### المتطلبات

- ويندوز 10 الإصدار 1809 أو أحدث، بنظام 64 بت.
- هاتف أندرويد وكابل USB، أو شبكة Wi‑Fi واحدة للاتصال اللاسلكي.
- تفعيل خيار «USB debugging» في الهاتف من: الإعدادات ‹ خيارات المطوّر.

### التثبيت

1. نزّل ملف التثبيت `Twindro-Setup-<version>.exe` من صفحة [الإصدارات على GitHub](https://github.com/aessamm/twindro/releases).
2. شغّل الملف واتبع الخطوات.

ملف التثبيت غير موقّع رقميًا حاليًا، فقد يعرض ويندوز تحذير SmartScreen. اختر «مزيد من المعلومات» ثم «تشغيل على أي حال». أُرسلت نسخة إلى متجر Microsoft وهي قيد المراجعة، وستتوفر منه بدون هذا التحذير بعد الموافقة عليها.

### إخلاء مسؤولية

تويندرو مشروع مستقل وليس تابعًا لشركة Genymobile ولا مدعومًا منها. «Android» علامة تجارية مملوكة لشركة Google LLC.

</div>
