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
- Connect over Wi-Fi without a cable: pair with a code on Android 11 or later (no cable needed at all), or plug in once, press Start, then unplug. Twindro remembers the phone for one-click reconnect.
- A "How to connect" guide that opens on first run, shows step by step how to turn on USB debugging, and updates by itself when the phone is found.
- Phone tools: take a screenshot, send files to the phone, install an app (APK) and open the recordings folder.
- Ready-made setups: show to others, record a tutorial, games, use the phone from here, and watch only. One click sets the right options.
- A keyboard shortcuts page listing every shortcut you can use in the phone window.
- Several phones at once: each phone gets its own window, and Start/Stop follows the phone you pick. Each phone keeps its own options.
- **Phone apps**: open any app of the phone in its own window (Android 11 or later), and pin favourite apps to the Home page.
- **Phone files**: a file manager for the phone, laid out like File Explorer. Browse with a list or picture thumbnails and a preview pane; create folders; rename, cut, copy, paste, move and delete; select several files; search in sub-folders; drag files between Explorer and the phone; install APK files.
- The phone card shows the Android version, battery level and free storage.
- Start with Windows and keep running in the notification area, with quick actions on its icon; optionally show the phone screen as soon as a phone is connected.
- The "Games" setup turns on game controller support, so a controller plugged into the computer works on the phone.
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

**From the Microsoft Store (recommended):** [get Twindro from the Microsoft Store](https://apps.microsoft.com/detail/9NH06VSJ8ZWR). It installs without a SmartScreen warning and updates through the Store.

**From GitHub:**

1. Download the latest installer, `Twindro-Setup-<version>.exe`, from [GitHub Releases](https://github.com/aessamm/twindro/releases).
2. Run it and follow the steps. The installer is available in English and Arabic.

The GitHub installer is **not code-signed**, so Windows SmartScreen may show a warning. Choose **More info**, then **Run anyway**.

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

## Code signing

The GitHub installer is not code-signed. The [Microsoft Store version](https://apps.microsoft.com/detail/9NH06VSJ8ZWR) is signed by Microsoft.

Releases are built from this repository by the [GitHub Actions workflow](.github/workflows/build.yml) on GitHub-hosted runners. Bundled third-party files are included unmodified.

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
- الاتصال بدون كابل عبر Wi‑Fi: بالإقران بكود في Android 11 أو أحدث دون أي كابل، أو بتوصيل الكابل مرة واحدة ثم فصله. ويتذكّر التطبيق الهاتف لإعادة الاتصال بنقرة واحدة.
- دليل «طريقة التوصيل» يظهر عند أول تشغيل، ويشرح خطوة بخطوة تفعيل «USB debugging»، ويتحدّث تلقائيًا عند العثور على الهاتف.
- أدوات الهاتف: لقطة شاشة، وإرسال ملفات إلى الهاتف، وتثبيت تطبيق (APK)، وفتح مجلد التسجيلات.
- إعدادات جاهزة: العرض للآخرين، وتسجيل شرح، والألعاب، واستخدام الهاتف من هنا، والمشاهدة فقط. نقرة واحدة تضبط الخيارات المناسبة.
- صفحة اختصارات لوحة المفاتيح التي يمكنك استخدامها في نافذة الهاتف.
- أكثر من هاتف في الوقت نفسه: لكل هاتف نافذة خاصة، وزر «ابدأ / إيقاف» يتبع الهاتف المختار. ويحتفظ كل هاتف بخياراته الخاصة.
- **تطبيقات الهاتف**: افتح أي تطبيق من الهاتف في نافذة خاصة به (Android 11 أو أحدث)، وثبّت تطبيقاتك المفضلة في الصفحة الرئيسية.
- **ملفات الهاتف**: مدير ملفات للهاتف يشبه مستكشف الملفات في ويندوز. تصفّح الملفات في قائمة أو بصور مصغّرة مع جزء للمعاينة، وأنشئ مجلدات، وأعد التسمية، وقص وانسخ والصق وانقل واحذف، وحدّد أكثر من ملف، وابحث داخل المجلدات الفرعية، واسحب الملفات بين المستكشف والهاتف، وثبّت ملفات APK.
- بطاقة الهاتف تعرض إصدار Android ومستوى البطارية والمساحة المتاحة.
- التشغيل مع ويندوز والبقاء في منطقة الإشعارات مع أوامر سريعة من أيقونته، ويمكن عرض شاشة الهاتف فور توصيله.
- إعداد «الألعاب» يفعّل دعم يد التحكم، فتعمل يد التحكم الموصّلة بالكمبيوتر على الهاتف.
- صفحة «الأمر والسجل» تعرض الأمر الذي ينفّذه التطبيق بالضبط.
- صفحة «حول» تعرض تراخيص المكوّنات المضمَّنة، ومعها أداة تحديث تفحص إصدارات GitHub.
- يتضمن التطبيق scrcpy الإصدار 5.0.1، فلا تحتاج إلى تثبيت أي شيء آخر.

### المتطلبات

- ويندوز 10 الإصدار 1809 أو أحدث، بنظام 64 بت.
- هاتف أندرويد وكابل USB، أو شبكة Wi‑Fi واحدة للاتصال اللاسلكي.
- تفعيل خيار «USB debugging» في الهاتف من: الإعدادات ‹ خيارات المطوّر.

### التثبيت

**من متجر Microsoft (الأفضل):** [ثبّت Twindro من متجر Microsoft](https://apps.microsoft.com/detail/9NH06VSJ8ZWR). يُثبَّت بدون تحذير SmartScreen ويتحدّث من المتجر.

**من GitHub:**

1. نزّل ملف التثبيت `Twindro-Setup-<version>.exe` من صفحة [الإصدارات على GitHub](https://github.com/aessamm/twindro/releases).
2. شغّل الملف واتبع الخطوات.

ملف التثبيت على GitHub غير موقّع رقميًا، فقد يعرض ويندوز تحذير SmartScreen. اختر «مزيد من المعلومات» ثم «تشغيل على أي حال».

### إخلاء مسؤولية

تويندرو مشروع مستقل وليس تابعًا لشركة Genymobile ولا مدعومًا منها. «Android» علامة تجارية مملوكة لشركة Google LLC.

</div>
