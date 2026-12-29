# Компоненты StreamDock для Windows x64

## В архиве GitHub Releases

| Компонент | Версия | Сведения о распространении |
|---|---|---|
| [.NET Runtime](https://github.com/dotnet/runtime) и [Windows Desktop](https://github.com/dotnet/wpf) | 8.0.34 | Файлы DotNet и WindowsDesktop в папке `licenses` |
| [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50) | 1.0.4402.50 | WebView2-LICENSE.txt и WebView2-NOTICE.txt |
| [Node.js](https://nodejs.org/dist/v26.15.1/) | 26.15.1 | Node-LICENSE.txt |
| [playwright-core](https://www.npmjs.com/package/playwright-core/v/1.66.1) | 1.66.1 | LICENSE, NOTICE, ThirdPartyNotices.txt и файлы *.LICENSE в `edge/node_modules/playwright-core` |

Установленные в системе Microsoft Edge и WebView2 Runtime используются по выбору пользователя. Дистрибутивы браузеров в архив не входят.

## Загрузка при первом запуске

После подтверждения StreamDock скачивает недостающие файлы из выпусков разработчиков по HTTPS. SHA-256 сверяется до сохранения программ и открытия ZIP. При ручной установке пользователь сам проверяет файлы. Существующие файлы в `tools` сохраняются.

| Файл | SHA-256 |
|---|---|
| [yt-dlp.exe · 2026.12.12](https://github.com/yt-dlp/yt-dlp/releases/tag/2026.12.12) | `4ECF269CF8D492DF9A1E5C8B52658A2B531BB18CB7739045229707FA3D8C76B6` |
| [ffmpeg-9.0.1-full_build.zip · Gyan](https://github.com/GyanD/codexffmpeg/releases/tag/9.0.1) | `2E8E28AF97C2AE338CCEF92E36DA9B2A4CD21D0CAD9DDE093545606CB07F5B00` |

Из архива FFmpeg используются только `bin/ffmpeg.exe` и `bin/ffprobe.exe`. Сумма ZIP указана в [манифесте WinGet](https://github.com/microsoft/winget-pkgs/blob/master/manifests/g/Gyan/FFmpeg/9.0.1/Gyan.FFmpeg.installer.yaml).

## Локальная полная сборка

В полный комплект Portable дополнительно входят yt-dlp.exe, FFmpeg и FFprobe. Для публикации на GitHub собирайте архив с параметром `-ForGitHub`.

* [Условия yt-dlp](https://github.com/yt-dlp/yt-dlp#licensing) различаются для исходного кода и готовой сборки PyInstaller. Файл yt-dlp-LICENSE.txt относится к исходному коду. Для исполняемого файла см. также [сторонние лицензии выпуска](https://github.com/yt-dlp/yt-dlp/blob/2026.12.12/THIRD_PARTY_LICENSES.txt) и GPLv3+.
* Использованная сборка FFmpeg 9.0.1-full_build от Gyan распространяется по GPLv3. Сведения о ней находятся в FFmpeg-README.txt и FFmpeg-LICENSE.txt. [Исходный код FFmpeg для этой версии](https://github.com/FFmpeg/FFmpeg/commit/bf1b838f2a).

Перед отдельным распространением полного комплекта проверьте условия для всех включённых программ и доступность соответствующего исходного кода, включая зависимости и инструкции по сборке. Условия сторонних компонентов относятся к их авторам и не определяют лицензию самого StreamDock.
