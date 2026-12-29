# Как работает StreamDock

Проследим путь от ссылки на урок до готового файла. Разберём, как программа выбирает поток, узнаёт длительность, показывает ход загрузки и сохраняет видео или звуковую дорожку в выбранном формате.

Для первого запуска и сборки открой [README](README.md). Для упражнений подойдёт собственное видео или запись, которую разрешено скачивать.

## 01. Что происходит после нажатия кнопки

Ты открыл страницу с уроком по съёмке. На ней есть кнопка воспроизведения, а кнопки скачивания нет. Откуда тогда StreamDock берёт видео?

Для воспроизведения браузер запрашивает у сервера данные. Иногда сервер отдаёт целый файл `lesson.mp4`. Иногда он присылает небольшой документ со списком частей. Такой документ называют **манифестом**. Плеер читает его и запрашивает части по мере просмотра.

StreamDock умеет идти двумя путями. Сначала попробуй «Найти видео». Если загрузчик не смог разобрать страницу или тебе нужна конкретная озвучка, открой плеер, выбери перевод и запусти видео.


    Ссылка на страницу
    ├─ Найти видео → адрес из поля ввода
    └─ Плеер или Edge → адрес выбранного потока
          ↓
    Анализ в yt-dlp → выбор качества, звука и формата → очередь
          ↓
    Загрузка → FFmpeg при необходимости → файл

### Какую часть работы выполняет .NET

Основная логика StreamDock написана на **C#**. **.NET** запускает этот код и даёт готовые средства для работы с файлами, процессами, JSON и отменой операций. **WPF** — часть .NET для создания окон Windows. Она отвечает за кнопки, отображение очереди и индикаторы прогресса.

Пока загрузчик ждёт ответ сайта, окно продолжает реагировать на нажатие «Отменить». Для этого приложение использует `await` и средства отмены в .NET.

| Компонент | Его работа в StreamDock |
|---|---|
| C# и WPF | Показывают окно, хранят выбор и управляют очередью. |
| WebView2 | Открывает страницу прямо в окне приложения. |
| Node.js и Playwright | Запускают отдельный Edge и передают программе сведения о его запросах. |
| yt-dlp | Изучает ссылку, перечисляет форматы и загружает выбранные данные. |
| FFmpeg и FFprobe | FFmpeg объединяет и преобразует дорожки. FFprobe читает свойства исходного файла и проверяет результат. |

> Над каждым фрагментом есть ссылка на исходный файл. Открой его и найди указанное имя через Ctrl+F. Отрывки кода показывают часть метода. Вымышленные данные приведены для примера.

## 02. Как кнопка запускает код

У каждой кнопки есть внешний вид и действие. Первое описано в файле `.xaml`, второе — в соседнем `.xaml.cs`. Найди в этом фрагменте слова `Content` и `Click`.

[MainWindow.xaml](MainWindow.xaml) · `Search`

```xml
<Button x:Name="Search" DockPanel.Dock="Right" Margin="10,0,0,0" MinWidth="138" Style="{StaticResource Action}" Click="Find" Content="Найти видео"/>
```

`Content` задаёт надпись «Найти видео». `Click="Find"` связывает нажатие с методом `Find`. Метод — именованный участок кода, который можно вызвать. Внутри него есть строка, где встречаются оба пути поиска.

[MainWindow.xaml.cs](MainWindow.xaml.cs) · `Find`

```csharp
media = await Engine.Analyze(stream?.Url ?? Url.Text.Trim(),cts.Token,stream?.Referer,status);
```

### Прочитаем эту строку по частям

| Запись | Человеческим языком |
|---|---|
| stream?.Url | Если выбран поток, возьми его адрес. Если выбора нет, получится null — отсутствие значения. |
| ?? Url.Text.Trim() | Если слева нет адреса, возьми текст из поля и убери пробелы по краям. |
| cts.Token | Передай сигнал, по которому поиск можно остановить. |
| stream?.Referer | Если известна страница, с которой плеер запросил видео, передай её адрес. |
| status | Сюда загрузчик сообщает, что сейчас происходит. |
| media = await … | Дождись результата, сохраняя отзывчивость окна, и запиши его в переменную media. |

Представь, что в поле стоит `https://example.org/lesson`. При обычном поиске в `Analyze` попадёт этот адрес. Если в плеере ты выбрал `https://cdn.example.org/master.m3u8`, туда попадёт уже адрес плейлиста.

[MainWindow.xaml.cs](MainWindow.xaml.cs) · `OpenPlayer`

```csharp
var dialog = new PlayerWindow(link,sender==EdgePlayer) { Owner=this };
if (dialog.ShowDialog()!=true || dialog.Selected==null) return;
stream=dialog.Selected;
Find(sender,e);
```

`ShowDialog()` ждёт, пока ты закроешь окно выбора. Если выбор отменён, `return` сразу завершает метод. Иначе программа запоминает выбранный поток в `stream` и вызывает тот же `Find`.

> Подсказка для чтения C#. Знак = записывает значение, == проверяет равенство, != проверяет различие. Условие if решает, выполнять ли следующий шаг. Точка открывает доступ к свойству или методу объекта.

## 03. Как ссылка превращается в выбор качества

Движок `Engine` сначала проверяет адрес, затем запускает `yt-dlp.exe` в отдельном процессе. Это самостоятельная программа, с которой StreamDock обменивается текстом.

[Engine.cs](Engine.cs) · `Analyze`

```csharp
return await Retry(async () => {
    var lines = new List<string>();
    await Run(url, ["--dump-json","--skip-download"], lines.Add, token, referer, progress);
    return Parse(url,lines,referer);
},progress,token);
```

`var lines` создаёт пустой список строк. `Run` запускает команду, а `lines.Add` добавляет каждую полученную строку в список. Ключ `--dump-json` просит сведения о ролике. Ключ `--skip-download` пропускает сохранение самого видео. Сетевые запросы для получения сведений всё равно нужны.

### Что такое JSON

Это текст, в котором данные распределены по именованным полям. Вот сокращённый учебный ответ загрузчика.

**Учебный пример · JSON**

```json
{
  "title": "Свет в кадре",
  "duration": 62,
  "formats": [
    { "format_id": "v1", "height": 720, "vcodec": "h264", "acodec": "none" },
    { "format_id": "a1", "vcodec": "none", "acodec": "aac", "language": "ru" }
  ]
}
```

`title` даёт название, `duration` — 62 секунды, то есть 1:02. В массиве `formats` две дорожки. У первой высота 720 пикселей и нет звука. У второй есть звук AAC и нет изображения. Для готового ролика обе дорожки понадобятся вместе.

[Engine.cs](Engine.cs) · `Parse`

```csharp
var line = raw.Trim().TrimStart('\uFEFF').TrimStart();
if (!line.StartsWith('{')) continue;
try {
    using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth=128 });
    var obj = doc.RootElement;
```

`Trim` убирает лишние пробелы, `TrimStart` — служебный символ в начале текста. Если строка не начинается с открывающей фигурной скобки, `continue` переходит к следующей. Для подходящей строки `JsonDocument.Parse` пытается прочитать поля.

> Почему иногда появляется ошибка JSON? Сервер мог вернуть страницу проверки, а загрузчик мог завершиться раньше времени. StreamDock пропускает повреждённые строки и ищет следующую пригодную запись. Если её нет, поиск повторяется. По одной ошибке JSON точную причину определить нельзя.

## 04. Как программа замечает видео

Страница может создать плеер только после твоего клика. При этом внутри страницы часто есть ещё одна страница — встроенная рамка, или `iframe`. Именно из неё могут идти запросы за видео.

### Встроенное окно

[PlayerWindow.xaml.cs](PlayerWindow.xaml.cs) · `Start`

```csharp
core.FrameCreated+=(_,e)=>WatchFrame(e.Frame);
core.WebResourceResponseReceived+=Observe;
probe="("+File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"edge","probe.js"))+")()";
timer.Start();
```

`+=` здесь означает «вызови этот метод, когда произойдёт событие». После создания рамки вызывается `WatchFrame`. Когда браузер получает ответ на запрос, вызывается `Observe`. Сценарий `probe.js` отдельно читает состояние плеера.

### Отдельное окно Edge

[edge/player.cjs](edge/player.cjs) · `launchPersistentContext`

```javascript
context = await chromium.launchPersistentContext('', {
  channel:'msedge', headless:false, chromiumSandbox:true, viewport:null,
  timeout:90000, acceptDownloads:false
});
```

`chromium.launchPersistentContext` запускает браузер через Playwright. Пустая строка в первом аргументе задаёт временный профиль. `channel` выбирает Edge, а `headless:false` делает окно видимым. Личные вкладки пользователя в этом процессе не участвуют.

[edge/player.cjs](edge/player.cjs) · `response`

```javascript
page.on('response', async r=>{
  const url=r.url(), request=r.request();
  if (![200,206].includes(r.status()) || request.method()!=='GET' || !valid(url)) return;
  const mime=r.headers()['content-type']||'';
```

Событие `response` возникает при получении ответа. Сценарий смотрит на адрес, способ запроса и код ответа. Для видео подходят и обычный ответ `200`, и `206`, когда сервер возвращает только запрошенную часть файла. Затем подходящие сведения отправляются в C#.

[EdgeSession.cs](EdgeSession.cs) · `Start`

```csharp
await child.StandardInput.WriteLineAsync(url);
while (await child.StandardOutput.ReadLineAsync() is string line) {
    if (stopped) continue;
    try {
        if (JsonSerializer.Deserialize<BrowserMessage>(line) is { } item) {
            finished=item.Ready==false;
            receive(item);
```

Первая строка передаёт адрес страницы процессу Node.js. Затем C# читает его сообщения по строкам. `Deserialize` превращает текст JSON в объект `BrowserMessage`. Например, в нём могут быть `Url` и `Mime` — адрес и тип содержимого.

> Что видит сайт? Браузер делает запросы для просмотра. При поиске и скачивании yt-dlp обращается к серверу отдельно. При HTTPS соединение шифруется, но сервер видит адрес подключения. StreamDock не создаёт VPN и не копирует cookies из окна плеера в загрузчик. Поэтому воспроизведение иногда работает, а загрузка получает отказ.

## 05. Почему один ролик даёт десятки запросов

Представь, что загружаются два плеера, рекламная вставка, несколько вариантов качества и первые части ролика. В списке запросов уже много адресов. Как выбрать один источник?

| Учебный адрес | Что с ним делать |
|---|---|
| /ads/preroll.mp4 | Возможная реклама. Убрать из основного списка и оставить в расширенном. |
| /master.m3u8 | Главный плейлист с вариантами качества. Показать как один источник HLS. |
| /720/index.m3u8 | Если этот адрес указан в главном плейлисте, связать с ним. |
| /720/seg-1.m4s | Часть видео. Отдельно выбирать её не нужно. |
| /trailer.mp4 | Самостоятельное видео. Короткая длительность сама по себе не доказывает, что это реклама. |

[PlayerWindow.xaml.cs](PlayerWindow.xaml.cs) · `Kind`

```csharp
mime=mime.Split(';')[0].Trim().ToLowerInvariant();
if (mime.Contains("mpegurl") || path.EndsWith(".m3u8")) return "HLS";
if (mime=="application/dash+xml" || path.EndsWith(".mpd")) return "DASH";
```

`mime` — тип содержимого, который указывает сервер. Если в нём есть `mpegurl` **или** адрес оканчивается на `.m3u8`, метод возвращает HLS. Знак `||` читается как «или». По похожему правилу распознаётся DASH.

[StreamCatalog.cs](StreamCatalog.cs) · `RegisterManifest`

```csharp
masters.Add(master.Url);
parents[key]=master.Url;
if (audio!=null) tracks[key]=audio;
```

Когда в главном плейлисте найден дочерний адрес `key`, программа запоминает его родителя. Зная, что `720/index.m3u8` относится к `master.m3u8`, можно показать один поток, а качество дать выбрать позже.

[StreamCatalog.cs](StreamCatalog.cs) · `Primary`

```csharp
bool Identified(StreamLink l) => l==Active || l.Seconds>0 || l.Description!="";
var candidates=Links.Where(x=>!x.IsAd).ToList();
bool fold=candidates.Count(x=>!Identified(x))>=5;
```

`!x.IsAd` читается как «признак рекламы выключен». `Where` оставляет только такие элементы. Когда остаётся не меньше пяти неопознанных записей, включается дополнительное сворачивание фоновых запросов.

> Если пропало нужное видео, открой «Показать остальные». Там доступны подозрительные ссылки и возможные повторы. Части файла, которые программа уверенно распознала как служебные, в этот список не попадают. Сама реклама на сайте может продолжать играть.

## 06. Откуда берутся минуты и секунды

Если плеер уже знает длительность, можно получить её прямо у элемента видео. Когда она ещё неизвестна, StreamDock ищет подсказки в манифесте.

[edge/probe.js](edge/probe.js) · `video.duration`

```javascript
Playing:!video.paused && !video.ended, Ready:video.readyState>0,
Visible:video.offsetWidth>0 && video.offsetHeight>0 && getComputedStyle(video).visibility!=='hidden',
Duration:Number.isFinite(video.duration) ? Math.round(video.duration) : 0,
```

`video.paused` отвечает за паузу, `readyState` показывает, успели ли загрузиться сведения о видео. `Number.isFinite` проверяет, можно ли использовать длительность как обычное число. Условие `проверка ? A : B` означает «при верном условии возьми A, иначе B». Ноль здесь означает, что время ещё неизвестно.

### HLS складывает длительности частей

Главный плейлист часто перечисляет только варианты качества. Когда плеер выбирает качество, он получает список частей. Число после `#EXTINF` — длительность следующей части в секундах. Вот учебный пример.

**Учебный плейлист HLS**

```m3u8
#EXTM3U
#EXTINF:4.5,
part1.ts
#EXTINF:5.5,
part2.ts
#EXTINF:3.0,
part3.ts
#EXT-X-ENDLIST
```

[StreamManifest.cs](StreamManifest.cs) · `Hls`

```csharp
if (double.TryParse(line[8..].Split(',')[0],NumberStyles.AllowDecimalPoint,
    CultureInfo.InvariantCulture,out double seconds)) total+=seconds;
```

`line[8..]` отрезает восемь символов `#EXTINF:`. В строке `4.5,` выражение `Split(',')[0]` берёт всё до первой запятой. Дальше `TryParse` превращает текст в число, а `total += seconds` прибавляет число к сумме. Получится 4,5 + 5,5 + 3 = 13 секунд.

[StreamManifest.cs](StreamManifest.cs) · `Hls`

```csharp
if (complete && valid && !segment && Variants.Count==0) Seconds=Round(total);
```

`&&` означает «и». Все проверки должны пройти одновременно. Для неполного плейлиста нельзя выдавать сумму видимых частей за длину всего ролика. Поэтому StreamDock ждёт признак конца `#EXT-X-ENDLIST` или указание, что это готовая запись `VOD`.

**Проверь себя.** Замени 3 секунды на 52. Получится 4,5 + 5,5 + 52 = 62 секунды, или 1:02. Если убрать отметку конца записи и не указать VOD, расчёт вернёт прочерк.

### DASH может сразу сообщить итог

[StreamManifest.cs](StreamManifest.cs) · `Dash`

```csharp
if ((string?)mpd.Attribute("type")!="dynamic") {
    Seconds=Round(Duration(mpd.Attribute("mediaPresentationDuration")));
    if (Seconds==0) {
        var periods=mpd.Elements(ns+"Period").Select(p=>Duration(p.Attribute("duration"))).ToArray();
        if (periods.Length>0 && periods.All(s=>s>0)) Seconds=Round(periods.Sum());
    }
```

В DASH длительность может быть указана в поле `mediaPresentationDuration`. Например, `PT1M2S` означает одну минуту и две секунды. Если общего времени нет, программа проверяет длительности всех периодов. Для динамического списка этот расчёт пропускается.

> Прочерк «—:—» означает нехватку данных. Запусти именно основной ролик и дождись загрузки первых частей. После выбора потока длительность может дополнительно сообщить yt-dlp.

## 07. Как StreamDock узнаёт, что играет сейчас

У плеера могут быть кнопки «Сезон 1», «Серия 4», «Дублированный». Посмотрим, как скрипт читает подписи этих кнопок.

[edge/probe.js](edge/probe.js) · `const choices`

```javascript
const choices=Array.from(player.querySelectorAll('.selects .select > button.select__item'),
  el=>clean(el.textContent)).filter(Boolean);
const season=choices.find(t=>/^сезон\s*\d+$/i.test(t));
const episode=choices.find(t=>/^серия\s*\d+$/i.test(t));
const dub=episode && choices.find(t=>t!==season && t!==episode && !/^\d+p$/i.test(t));
```

`querySelectorAll` находит элементы с подходящей разметкой. `choices` хранит их подписи. `find` выбирает первое совпадение. В шаблоне `\d+` означает одну или несколько цифр. Затем код ищет оставшуюся подпись, исключая сезон, серию и качество вида `720p`. Это предположение, и на другой странице оно может оказаться ошибочным.

### Как связать надпись с адресом

[StreamCatalog.cs](StreamCatalog.cs) · `Observe`

```csharp
foreach (var sample in samples.OrderByDescending(s=>s.Playing).ThenByDescending(s=>s.Visible)
    .ThenByDescending(s=>s.Ready).ThenByDescending(s=>s.Stamp)) {
```

Если на странице несколько видео, сначала проверяются те, которые играют. Затем учитываются видимость, готовность и время запроса. Для связи с потоком программа сначала пробует прямой адрес, затем недавний известный плейлист. Когда адрес скрыт за `blob:`, дополнительной подсказкой служит длительность с допуском в одну секунду. При нескольких разных совпадениях одной длительности недостаточно.

### Когда перевод выбирается автоматически

[Engine.cs](Engine.cs) · `MatchVoice`

```csharp
public static Voice? MatchVoice(Media media,string? label)
{
    if (string.IsNullOrWhiteSpace(label)) return null;
    var matches=media.Voices.Where(v=>string.Equals(v.Name,label,StringComparison.OrdinalIgnoreCase)).ToList();
    return matches.Count==1 ? matches[0] : null;
}
```

В плеере выбрано «Студия А». В списке звуковых дорожек одна дорожка называется «Студия А». Тогда `matches.Count` равен 1, и метод возвращает эту дорожку. Если совпадений два или ни одного, метод возвращает `null`. Перед скачиванием проверь поле озвучки.

> Программа не распознаёт голоса на слух. Метка ● указывает на поток, который она связала с плеером. Если связь неточная, выбери другую строку вручную. «К текущему» вернёт автоматическое переключение.

## 08. Что меняет кнопка «Скачать»

К этому моменту известны ссылка, качество, папка, звуковая дорожка и формат файла. Все эти параметры нужны для одной загрузки. Следующая ссылка может требовать других настроек.

Важно различать два выбора. **Качество** относится к исходному потоку, например к видео высотой 720 пикселей. **Формат** относится к файлу, который останется на диске. Из одного урока можно получить видео MP4 с озвучкой или MP3 для прослушивания.

[FormatPicker.xaml.cs](FormatPicker.xaml.cs) · `Configure`

```csharp
foreach (var (format,button) in buttons)
    button.IsEnabled=format==OutputFormat.Auto ? allowAuto : format.IsAudio() ? audio : video;
```

Для каждой кнопки метод проверяет, доступен ли её вариант. При отсутствии FFmpeg или FFprobe остаётся «Авто». Если у источника есть только звук, программа отключает форматы видео. Выбранное значение хранится в `OutputPicker.Selected`.

[MainWindow.xaml.cs](MainWindow.xaml.cs) · `Enqueue`

```csharp
AddJob(new Job(selected,choice,Folder.Text,new(limit,voice,OutputPicker.Selected)));
Url.Clear();
Url.Focus();
```

`new Job(...)` создаёт задание. Последний аргумент — объект `DownloadSettings`, в котором хранятся лимит скорости, озвучка и формат. Поле ссылки теперь можно очистить. Метод `AddJob` рисует карточку и помещает задание в очередь.

[MainWindow.xaml.cs](MainWindow.xaml.cs) · `AddJob`

```csharp
waiting.Enqueue(job);
_ = Drain();
```

[MainWindow.xaml.cs](MainWindow.xaml.cs) · `Drain`

```csharp
if (active != null) return;
while (!closing && waiting.TryDequeue(out var job)) {
    if (job.Done) continue;
    active=job;
```

`Enqueue` ставит задание в конец очереди. `Drain` берёт первое доступное. Если другая загрузка ещё активна, новый вызов `Drain` сразу возвращается. Уже запущенный цикл сам дойдёт до следующего задания.

### Почему 0,5 превращается в 524288

[MainWindow.xaml.cs](MainWindow.xaml.cs) · `TryRate`

```csharp
bytes=0;
if (string.IsNullOrWhiteSpace(text)) return true;
if (!decimal.TryParse(text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var mb)
    || mb>10000 || mb<0 || (mb>0 && mb<0.001m)) return false;
bytes=(long)(mb*1048576);
return true;
```

В интерфейсе подписано «МБ/с». Для расчёта программа использует 1 048 576 байт на единицу, то есть 1 МиБ. Запятая заменяется точкой. Пустое поле и ноль снимают лимит. При положительном значении приложение переводит скорость в байты в секунду и отбрасывает дробную часть байта.

[Engine.cs](Engine.cs) · `DownloadSource`

```csharp
if (settings.BytesPerSecond > 0) args.AddRange(["--limit-rate",settings.BytesPerSecond.ToString(CultureInfo.InvariantCulture),
    "--concurrent-fragments","1","--downloader","native"]);
```

`--limit-rate` передаёт ограничение загрузчику. `--concurrent-fragments 1` задаёт по одной части одновременно. Проигрывание в браузере и поиск форматов этим параметром не ограничиваются.

**Проверь себя.** При 0,5 МБ/с в команду попадёт `--limit-rate 524288`. Загрузка 100 МиБ при постоянной скорости займёт примерно 200 секунд. При нуле ограничение снимается.

> Лимит запоминается при создании задания. Если изменить поле во время скачивания, текущая загрузка сохранит старое значение. Кнопка «Повторить» прочитает новое.

## 09. Как программа узнаёт, что всё готово

### Как выбрать исходные дорожки

Для нашего урока ты выбрал 720p и отдельный русский звук. Метод `SelectFormat` составляет выражение, с которым yt-dlp найдёт нужные дорожки. Параметр `audioOnly` включается при выборе аудиоформата или когда сам источник содержит только звук.

[Engine.cs](Engine.cs) · `SelectFormat`

```csharp
if (voice == null) return audioOnly ? "ba/b" : choice.Selector;
if (audioOnly) return (voice.Separate ? "ba" : "b")+voice.Filter;
string height = choice.Height is int h ? $"[height={h}]" : "";
if (!voice.Separate) return "b"+height+voice.Filter;
var sound = "ba"+voice.Filter;
return $"bv{height}+{sound}";
```

В учебном JSON из раздела 03 у русской дорожки идентификатор `a1`. При выборе этой дорожки получится одно из двух выражений.

| Что сохранить | Что запросит yt-dlp |
|---|---|
| Видео 720p с выбранным звуком | `bv[height=720]+ba[format_id=a1]` |
| Только выбранный звук | `ba[format_id=a1]` |

Здесь `bv` означает лучшее подходящее видео без звука, `ba` — лучший подходящий звук без видео. Знак `+` просит объединить дорожки с помощью FFmpeg. Если для аудио выбрана автоматическая озвучка, запись `ba/b` задаёт приоритет отдельному звуку. Если его нет, загрузчик попробует получить видео со звуком. Поэтому даже для MP3 иногда приходится скачивать целый ролик.

### Что попадает на индикатор прогресса

**Два примера сообщений от yt-dlp**

```text
P|42.0%|512KiB/s|00:58
F|C:\Videos\Урок [bc3a24fe017d].mp4
```

[Engine.cs](Engine.cs) · `ReadLine`

```csharp
void ReadLine(string line) {
    if (line.StartsWith("F|")) file = line[2..];
    if (!line.StartsWith("P|")) return;
    var parts = line.Split('|');
    if (parts.Length < 4) return;
```

Префикс `P|` обозначает ход работы. `Split` делит строку по вертикальной черте на четыре поля. В примере загружено 42% данных, скорость составляет 512 КиБ/с, а до конца загрузки осталось примерно 58 секунд. Сообщение `F|` приходит после перемещения файла. Запись `line[2..]` убирает два первых символа и оставляет путь. В квадратных скобках виден идентификатор задания.

[Engine.cs](Engine.cs) · `DownloadSource`

```csharp
await Run(media.Url,args.ToArray(),ReadLine,token,media.Referer,progress);
if (!File.Exists(file)) throw new IOException("Загрузка завершилась без выходного файла.");
return file;
```

Когда процесс yt-dlp успешно завершился, `File.Exists` проверяет наличие результата на диске. Полоса загрузки может показать 100%, пока программа ещё объединяет дорожки. Если выбран конкретный формат, впереди есть ещё один этап.

### Как из AAC получается MP3

[Engine.cs](Engine.cs) · `Download`

```csharp
var staging=convert ? Path.Combine(folder,".streamdock-"+settings.Id) : folder;
Directory.CreateDirectory(staging);
var raw=await DownloadSource(media,choice,staging,progress,token,settings);
if (!convert) return raw;
```

Для «Авто» программа возвращает файл, подготовленный yt-dlp. При выборе конкретного формата она скачивает исходные данные в отдельную папку задания, проверяет путь и передаёт файл в `Transcoder.ConvertAsync`.

[Transcoder.cs](Transcoder.cs) · `AudioArgs`

```csharp
case "mp3": args.AddRange(["-c:a","libmp3lame","-q:a","0"]); break;
```

Наша исходная дорожка сжата кодеком AAC. Чтобы получить MP3, программа просит FFmpeg закодировать звук с помощью `libmp3lame`. Если исходный кодек уже подходит, `AudioArgs` выбирает `-c:a copy` и FFmpeg копирует звук без повторного сжатия. Перекодирование записи с потерями в FLAC не восстановит утраченную информацию.

[Transcoder.cs](Transcoder.cs) · `ConvertAsync`

```csharp
var result=await Probe(temporary,token);
if ((result.Video!=null)==format.IsAudio() || (audio!=null && result.Audio.Length==0))
    throw new IOException("Не удалось проверить дорожки результата.");
```

FFmpeg пишет результат во временный файл. Затем `Probe` запускает FFprobe и проверяет состав дорожек. Для MP3 ожидается звук без видеоряда. Для видео требуется видеодорожка, а если был выбран звук, то и аудиодорожка.

После проверки программа перемещает готовый файл в выбранную папку. Если имя занято, она пробует добавить ` (2)`, затем ` (3)` и так далее. После успешного преобразования программа пытается удалить загруженный промежуточный файл и его пустую папку. При обрыве или ошибке папка `.streamdock-…` может остаться на диске для повторной попытки.

### Что происходит при обрыве

[Engine.cs](Engine.cs) · `Retry`

```csharp
for (int attempt = 1; ; attempt++) {
    try { return await action(); }
    catch (TemporaryFailure ex) when (attempt < 3) {
        var delay = TimeSpan.FromSeconds(attempt * 2);
        progress?.Report(new(null, $"{ex.Message} Повтор {attempt}/2 через {delay.TotalSeconds} с…"));
        await Task.Delay(delay,token);
```

Внешний цикл повторяет действие при временной ошибке. Если первая попытка не удалась, он ждёт две секунды, после второй — четыре. После третьей ошибка передаётся в окно. У самого yt-dlp есть дополнительные повторы отдельных запросов.

Ключи `--part` и `--continue` помогают продолжить незавершённую загрузку. Для повтора сохраняется идентификатор задания. Возможность докачки зависит от сервера и срока действия ссылки.

| Симптом | Что проверить |
|---|---|
| «Сайт не отвечает» | Поиск ограничен шестью минутами. Тайм-аут сетевой операции yt-dlp составляет 90 секунд. Если страница открывается, повтори поиск. |
| HTTP 403 | Сервер отклонил запрос. Проверь доступ к странице. Если сайт просит подтверждение, пройди его вручную. Даже после этого отдельный запрос загрузчика может быть отклонён. |
| Видео видно, но потока нет | Выбери серию и запусти воспроизведение. Проверь расширенный список и другой режим плеера. Некоторые источники требуют защищённую сессию. Загрузка DRM-видео не поддерживается. |
| Звук отличается от выбранного | Сверь название дорожки после анализа. Одинаковые названия не дают однозначного выбора. |

## 10. Чем отличаются сборки для Windows x64

Для комплекта `win-x64` из GitHub Releases внешние утилиты нужно подготовить отдельно. Порядок установки описан в [README](README.md). При локальной сборке Portable скрипт собирает программу, среду .NET и утилиты в одном архиве.

[StreamDock.csproj](StreamDock.csproj) · `StreamDockPortable`

```xml
<SelfContained>true</SelfContained>
<PublishSingleFile>true</PublishSingleFile>
<IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>
```

Идентификатор `win-x64` обозначает целевую платформу. В настройках Portable параметр `SelfContained` включает среду .NET. Параметр `PublishSingleFile` упаковывает основную программу и среду выполнения в один исполняемый файл. Внешние утилиты и скрипты должны оставаться рядом с ним.

**Пример содержимого папки Portable**

```text
StreamDock-Portable/
  StreamDock.exe     Окно и встроенная .NET
  tools/             yt-dlp, FFmpeg, FFprobe, Node.js
  edge/              Сценарии и библиотека Playwright
  licenses/          Лицензии компонентов
  Portable.txt       Краткая инструкция
  Data/              Появляется при сохранении настроек
```

[App.xaml.cs](App.xaml.cs) · `DataDirectory`

```csharp
internal static string DataDirectory => Portable
    ? Path.Combine(AppContext.BaseDirectory,"Data")
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"StreamDock");
```

В Portable папка `Data` находится рядом с программой. В обычной версии настройки лежат в `%LOCALAPPDATA%\StreamDock`. Встроенное окно использует WebView2 Runtime компьютера, отдельное окно — установленный Edge. Для прямого скачивания по ссылке открывать окно браузера не требуется.

### Как самому найти нужный участок кода

| Вопрос | Где искать через Ctrl+F |
|---|---|
| Как поменять текст кнопки? | MainWindow.xaml → Content="Найти видео" |
| Где начинается поиск? | MainWindow.xaml.cs → Find, затем Engine.cs → Analyze |
| Как передаются команды загрузчику? | Engine.cs → Run и start.ArgumentList |
| Как задаётся формат файла? | FormatPicker.xaml.cs → Configure и Select, затем MainWindow.xaml.cs → Enqueue |
| Где проверяется результат конвертации? | Transcoder.cs → ConvertAsync и Probe |
| Как распознаётся тип видео? | PlayerWindow.xaml.cs → Kind |
| Как определяется текущая серия? | edge/probe.js → choices, затем StreamCatalog.cs → Observe |
| Откуда время и реклама? | StreamManifest.cs → Hls и Dash, StreamCatalog.cs → AdAddress и Primary |
| Где выдаётся сообщение при сбое? | Engine.cs → Explain |
| Как собирается Portable? | StreamDock.csproj → StreamDockPortable, затем build-portable.ps1 |

> Упражнение на пять минут. Открой `MainWindow.xaml` и найди `Click="Find"`. В `MainWindow.xaml.cs` найди вызов `Engine.Analyze`. Затем в `Engine.cs` найди `--skip-download` и отдельно `--no-simulate`. Ты проследишь, где программа запрашивает сведения о видео и где начинает сохранять его. Менять код для этого не нужно.

### Как проверить конвертацию на собственном компьютере

После подготовки среды сборки по [README](README.md) запусти из папки проекта следующий тест. Ему нужны FFmpeg и FFprobe в `PATH`.

```powershell
dotnet run --project tests/Smoke.csproj -- --convert
```

[Тестовая программа](tests/Program.cs) создаст в `.test` трёхсекундный ролик с цветным узором и звуковым тоном. [Проверки конвертации](tests/ConversionTests.cs) обработают его во всех двенадцати форматах. Загружать видео с сайта для этого не нужно.

Сравни строки `OK MP4` и `OK MP3` в выводе. В первой должны быть указаны кодеки видео и звука, во второй — только звука. Отдельные проверки подтверждают, что программа сохраняет исходный файл, избегает совпадений имён, выбирает нужную дорожку и удаляет незавершённый результат при отмене конвертации.
