<div dir="rtl">

<p align="center">
  <img src="assets/brand/logo/nova-mark.png" width="92" alt="لوگوی Nova Media" />
</p>

<h1 align="center">Nova Media</h1>

<p align="center">
  <strong>یک مدیاسنتر سریع و شبیه نتفلیکس برای ویندوز — با موتور <code>libmpv</code>، بدون نیاز به سرور و با کنترل صوتی ۱۰۰٪ آفلاین.</strong>
</p>

<p align="center">
  <a href="README.md">English</a> · <strong>فارسی</strong>
</p>

<p align="center">
  <a href="https://github.com/prof-javad/NovaMedia/releases/latest"><img alt="آخرین نسخه" src="https://img.shields.io/github/v/release/prof-javad/NovaMedia?display_name=tag&sort=semver&color=22D3EE"></a>
  <a href="LICENSE"><img alt="مجوز GPL-3.0" src="https://img.shields.io/badge/licence-GPL--3.0--or--later-blue"></a>
  <img alt="ویندوز ۱۰ و ۱۱ ۶۴ بیتی" src="https://img.shields.io/badge/Windows-10%201809%2B%20x64-0078D4">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10%20Self--Contained-512BD4">
  <img alt="کنترل صوتی آفلاین" src="https://img.shields.io/badge/Voice-100%25%20Offline%20(Vosk)-A855F7">
</p>

<p align="center">
  <img src="docs/images/home-hero.jpg" alt="صفحه خانه Nova Media با بنر فیلم و کتابخانه" width="100%" />
</p>

<p align="center">
  <a href="https://github.com/prof-javad/NovaMedia/releases/latest"><strong>⬇ دانلود آخرین نسخه</strong></a>
  &nbsp;·&nbsp;
  <a href="#مقایسه-با-برنامه‌های-مشابه">مقایسه</a>
  &nbsp;·&nbsp;
  <a href="#امکانات-کلیدی">امکانات</a>
  &nbsp;·&nbsp;
  <a href="#ساخت-از-سورس">ساخت از سورس</a>
  &nbsp;·&nbsp;
  <a href="CHANGELOG.md">تغییرات نسخه‌ها</a>
</p>

---

## چرا Nova Media؟

بیشتر برنامه‌های پخش ویدیو شما را بین دو انتخاب محدود می‌کنند: یک پلیر ساده بدون کتابخانه، یا یک سرور سنگین در پس‌زمینه که باید راه‌اندازی و نگهداری شود. **Nova Media** یک برنامه دسکتاپ بومی ویندوز است که هم یک کتابخانه پوستری زیبا شبیه سرویس‌های استریم برای فایل‌های لوکال و شبکه شما می‌سازد و هم یک پلیر قدرتمند مبتنی بر `libmpv` داخل خودش دارد.

- **بدون سرور، بدون حساب کاربری، بدون تلمتری.** نصب کنید، پوشه فیلم‌ها را معرفی کنید و تماشا کنید.
- **فایل‌هایتان دست‌نخورده می‌مانند.** Nova Media هیچ فایلی را جابه‌جا، تغییرنام یا آپلود نمی‌کند.
- **مناسب میز کار و مبل (TV / ایرموس).** ناوبری کامل با ماوس، کیبورد، جهت‌های D-Pad و ایرموس با مخفی‌سازی خودکار نشانگر.
- **حفظ حریم خصوصی به‌صورت پیش‌فرض.** کلیدهای متادیتا و زیرنویس (TMDB، OMDb، OpenSubtitles، Subsource، Trakt) اختیاری هستند و فقط روی سیستم خودتان در `config.json` ذخیره می‌شوند.

---

## مقایسه با برنامه‌های مشابه

هر کدام از برنامه‌های زیر برای هدف مشخصی ساخته شده‌اند. مقایسه واقعی و منصفانه برای **استفاده لوکال روی دسکتاپ ویندوز و نمایشگر/تلویزیون**:

| قابلیت | **Nova Media** | Jellyfin | Plex | Kodi |
|---|:---:|:---:|:---:|:---:|
| **بدون نیاز به سرور پس‌زمینه** | ✅ | ❌ | ❌ | ✅ |
| **کنترل صوتی ۱۰۰٪ آفلاین (داخلی)** | ✅ | ❌ | ❌ | ❌ |
| **پخش تمام‌صفحه تریلر (تک‌کلیک / صوتی)** | ✅ | ➖ | ➖ | ➖ |
| **ویدیوی Intro شروع برنامه (آماده + دلخواه + پیش‌نمایش)** | ✅ | ➖ | ➖ | ➖ |
| **موتور داخلی `libmpv` (D3D11 و HDR Tone Mapping)** | ✅ | ➖ | ➖ | ➖ |
| **بدون حساب کاربری و کاملاً خصوصی** | ✅ | ✅ | ❌ | ✅ |
| **رابط کاربری مناسب D-Pad و ایرموس** | ✅ | ➖ | ➖ | ✅ |
| **دانلودر داخلی زیرنویس (OpenSubtitles و Subsource)** | ✅ | ➖ | ➖ | ➖ |
| **نصب‌کننده سبک ویندوز و نسخه پرتابل** | ✅ | ➖ | ➖ | ✅ |
| **استریم راه‌دور به موبایل و تلویزیون‌های دیگر** | ❌ | ✅ | ✅ | ➖ |

*راهنما: `✅` به‌صورت داخلی و آماده · `➖` نیازمند افزونه، تنظیمات اضافه یا نسخه پولی · `❌` برای این کاربرد طراحی نشده*

---

## امکانات کلیدی

### ۱. صفحه خانه سینمایی و کتابخانه پوستری

فیلم‌ها، سریال‌ها، کالکشن‌ها، باکس‌ست‌ها، عناوین دیده‌نشده و پلی‌لیست‌های هوشمند را در یک نوار بالای تمیز و سریع مرور کنید؛ با امکان شخصی‌سازی ردیف‌های صفحه Home، تغییر اندازه پوسترها، امتیازهای TMDB / IMDb / Rotten Tomatoes و جست‌وجوی لحظه‌ای.

<p align="center">
  <img src="docs/images/movies.jpg" alt="صفحه لیست فیلم‌ها در Nova Media" width="100%" />
</p>

### ۲. صفحه جزئیات کامل و پخش تمام‌صفحه تریلر

هر فیلم و سریال دارای بنر پس‌زمینه، لوگو، خلاصه داستان، امتیازها، صفحه بازیگران و عوامل، تصاویر قسمت‌ها، انتخابگر نسخه (مثلاً 1080p و 4K) و دسترسی سریع به امکانات است:

- **Watch Trailer:** با کلیک راست روی هر پوستر، منوی سه‌نقطه در صفحه جزئیات، یا دستور صوتی **`Show Trailer`**، تریلر به‌صورت تمام‌صفحه و آنلاین پخش می‌شود و با بستن آن دقیقاً به همان موقعیت قبلی برمی‌گردید.
- **دانلود زیرنویس** مستقیم از منوی کلیک راست یا سه‌نقطه (**OpenSubtitles** و **Subsource**).
- **حذف از دیسک (`Delete from disk`)** با پنجره تأیید که برای جلوگیری از حذف اشتباهی روی گزینه **No** قرار دارد.
- **ویرایش جزئیات** برای تغییر عنوان، سال، خلاصه، ژانر، پوستر یا بنر.

<p align="center">
  <img src="docs/images/details.jpg" alt="صفحه جزئیات فیلم Rogue One در Nova Media" width="100%" />
</p>

### ۳. کنترل صوتی ۱۰۰٪ آفلاین (`Nova ...`)

با استفاده از **Vosk + NAudio**، تشخیص گفتار **۱۰۰٪ به‌صورت آفلاین** روی سیستم خودتان اجرا می‌شود — بدون نیاز به اینترنت و بدون ارسال صدا به هیچ سروری. تا زمانی که در **Quick Setup** یا **Settings → Voice** آن را روشن نکنید، کاملاً غیرفعال است.

- **دو حالت شنود:** **Push to talk** (نگه‌داشتن کلید میانبر) یا **Always listening** (شنود پیوسته با بافر pre-roll).
- **تنظیم دستی میکروفون:** اسلایدر **Microphone sensitivity** و دکمه **Listen** برای شنیدن زنده صدای میکروفون حین تنظیم.
- **پشتیبانی از پلیر داخلی و پلیرهای خارجی:** سازگار با **Nova Media**، **VLC**، **MPC-HC**، **MPC-BE**، **PotPlayer**، **mpv** و **mpv.net**.
- **فرمان‌های سراسری برنامه** (با نمایش پیام Toast یکپارچه): `Nova Play` / `Pause` / `Stop` / `Mute` / `Fullscreen`، `Show Trailer`، `Find Subtitles`، `Rescan`، `Continue Watching`، تغییر تم (`Light` / `Dark` / `Neon`) و ناوبری بین صفحه‌ها.

<p align="center">
  <img src="docs/images/voice-settings.jpg" alt="تنظیمات کنترل صوتی آفلاین در Nova Media" width="100%" />
</p>

### ۴. ویدیوهای Intro شروع برنامه و شخصی‌سازی

هنگام باز کردن Nova Media، یک ویدیوی کوتاه شروع برنامه پخش می‌شود تا کتابخانه شما بی‌صدا در پس‌زمینه آماده شود (مبتنی بر `libmpv` و بدون وابستگی به Windows Media Player):

- **ویدیوهای آماده داخل برنامه:** **Wednesday** *(پیش‌فرض)*، **Star Wars** و **The Witcher**.
- **افزودن ویدیوی دلخواه:** هر فایل `.mp4`، `.webm`، `.mkv`، `.mov`، `.m4v` یا `.avi` را اضافه کنید و بدون نیاز به بستن برنامه با دکمه **Preview** ببینید.
- **رد کردن آنی (Skip):** با کلیک یا زدن هر کلیدی بلافاصله با `fade` نرم وارد صفحه Home می‌شوید (بدون تداخل با پوسترها یا تکرار کلید).
- **تم‌ها و رنگ‌بندی:** **Neon Aurora**، **Dark**، **Light** و **Match Windows** به همراه ۱۰ رنگ قابل انتخاب (از جمله رنگ **Neon** روی همه تم‌ها).
- **اجرای سریع در Startup ویندوز:** استفاده از Task Scheduler برای اجرای فوری هنگام روشن شدن سیستم و بازگشایی خودکار پس از آپدیت داخلی.

<p align="center">
  <img src="docs/images/intro-settings.jpg" alt="تنظیمات Intro و استایل کنترلر در Nova Media" width="100%" />
</p>

### ۵. پلیر قدرتمند داخلی (`libmpv`)

- دیکود سخت‌افزاری **D3D11**، تبدیل **HDR به SDR** و همگام‌سازی روان با صدا.
- **۴ استایل کنترلر:** **Modern**، **VLC**، **Classic bar** و **Floating pill**.
- **پیش‌نمایش تصویر روی نوار زمان**، **رد کردن Intro / Recap / Credits**، پخش خودکار قسمت بعدی (**Up Next**)، بوکمارک، حالت شب صوتی و بارگذاری خودکار زیرنویس.
- **تشخیص هوشمند پلیرهای خارجی** (VLC، PotPlayer، MPC-HC/BE، mpv، mpv.net یا انتخاب دستی فایل `.exe`).

<p align="center">
  <img src="docs/images/player.png" alt="پلیر داخلی libmpv در Nova Media" width="100%" />
</p>

---

## نصب و اجرا

آخرین نسخه را از صفحه [GitHub Releases](https://github.com/prof-javad/NovaMedia/releases/latest) دانلود کنید:

1. **نصب‌کننده ویندوز (پیشنهادی):** `NovaMedia-*-win-x64-setup.exe`
   - نصب بدون نیاز به دسترسی Admin، همراه با بررسی و نصب آپدیت از داخل برنامه.
2. **نسخه پرتابل:** `NovaMedia-*-win-x64-portable.zip`
   - در هر پوشه‌ای استخراج و اجرا کنید. با ساختن یک فایل خالی با نام `portable.txt` کنار فایل اجرایی، همه تنظیمات و دیتابیس در پوشه `data\` همان‌جا ذخیره می‌شوند.

در کنار هر نسخه فایل `SHA256SUMS.txt` برای بررسی سلامت دانلود قرار می‌گیرد.

---

## کلیدهای API اختیاری

برنامه بدون هیچ کلیدی هم روی فایل‌های لوکال کار می‌کند. برای دریافت پوسترها، امتیازها و زیرنویس‌ها می‌توانید کلید رایگان خودتان را در **Quick Setup** یا **Settings → Accounts** وارد کنید:

| سرویس | کاربرد |
|---|---|
| [TMDB](https://www.themoviedb.org/settings/api) | پوستر، بنر، لوگو، خلاصه، بازیگران، امتیاز، باکس‌ست و تریلر |
| [OMDb](https://www.omdbapi.com/apikey.aspx) | امتیاز IMDb و Rotten Tomatoes |
| [OpenSubtitles](https://www.opensubtitles.com/en/consumers) | جست‌وجو و دانلود خودکار/دستی زیرنویس |
| [Subsource](https://subsource.net/) | منبع جایگزین زیرنویس |
| [Trakt](https://trakt.tv/oauth/applications) | همگام‌سازی اختیاری سابقه تماشا |

---

## ساخت از سورس

نیازمندی‌ها: [.NET 10 SDK](https://dotnet.microsoft.com/download) روی ویندوز، فایل `libmpv-2.dll` (۶۴ بیتی) و (در صورت نیاز به کنترل صوتی) مدل انگلیسی Vosk:

```powershell
git clone https://github.com/prof-javad/NovaMedia.git
cd NovaMedia

# Place libmpv-2.dll in third_party\libmpv\
# (Optional) Extract vosk-model-small-en-us-0.15 into third_party\vosk-model\
dotnet build Lumina.sln -c Release
dotnet run --project src/Lumina -c Release
```

اجرای تست‌ها:

```powershell
dotnet test tests\Lumina.Tests -c Release
```

ساخت نصب‌کننده و نسخه پرتابل (نیازمند [Inno Setup 6](https://jrsoftware.org/isinfo.php)):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package.ps1 -NoKeys
```

---

## مستندات تکمیلی

- [شروع کار (انگلیسی)](docs/getting-started.md) · [راهنمای کاربر](docs/user-guide.md) · [میانبرهای کیبورد و ماوس](docs/shortcuts.md)
- [مرجع تنظیمات](docs/settings.md) · [رفع اشکال](docs/troubleshooting.md)
- [تغییرات نسخه‌ها (`CHANGELOG.md`)](CHANGELOG.md) · [نقشه راه (`ROADMAP.md`)](ROADMAP.md)
- [مشارکت (`CONTRIBUTING.md`)](CONTRIBUTING.md) · [امنیت (`SECURITY.md`)](SECURITY.md) · [قوانین رفتاری (`CODE_OF_CONDUCT.md`)](CODE_OF_CONDUCT.md)

---

## تشکر ویژه

تشکر صمیمانه از سازندگان این دو پروژه متن‌باز که نقش بسیار مهمی در شکل‌گیری Nova Media داشتند:

- **[Lumina](https://github.com/shiftedx/lumina)** (ساخته `shiftedx`) — پروژه اصلی که Nova Media از آن فورک شده و بر پایه آن توسعه یافته است.
- **[subsourceCLI](https://github.com/saeedrss/subsourceCLI)** (ساخته `saeedrss`) — الهام‌بخش و پایه سیستم دانلود خودکار زیرنویس فارسی در Nova Media.

## حریم خصوصی و مجوز

- **حریم خصوصی:** Nova Media فاقد حساب کاربری، تلمتری و ردیابی است. ارتباط شبکه فقط زمانی انجام می‌شود که خودتان سرویس‌های متادیتا، زیرنویس، تریلر، Trakt یا بررسی آپدیت را فعال/اجرا کنید.
- **مجوز:** نرم‌افزار آزاد و متن‌باز تحت مجوز **GNU General Public License v3.0 or later** ([LICENSE](LICENSE))، بر پایه کدبیس Lumina.
- **قدرت‌گرفته از:** [mpv / libmpv](https://mpv.io/) · [FFmpeg](https://ffmpeg.org/) · [Vosk](https://alphacephei.com/vosk/) · [NAudio](https://github.com/naudio/NAudio) · [WPF-UI](https://github.com/lepoco/wpfui) · [Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/) · [Inno Setup](https://jrsoftware.org/isinfo.php)

جزئیات مجوزهای شخص ثالث در [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) آمده است.

*این محصول از API سایت TMDB استفاده می‌کند اما توسط TMDB تأیید یا حمایت نشده است. اطلاعات و تصاویر از [TMDB](https://www.themoviedb.org/) و امتیازها از [OMDb](https://www.omdbapi.com/) دریافت می‌شوند.*

</div>
