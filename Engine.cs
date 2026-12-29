using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Globalization;
using System.Text.RegularExpressions;

namespace StreamDock;

public record Choice(string Label, string Selector, int? Height = null);
public record Voice(string Label, string Filter, bool Separate, string? Name=null);
public record Media(string Url, string Title, List<Choice> Options, List<Voice> Voices, string? Referer = null,
    string CaptureLabel = "", int Seconds = 0, bool AudioOnly=false);
public record DownloadSettings(long BytesPerSecond = 0, Voice? Voice = null, OutputFormat Format=OutputFormat.Auto)
{
    // Keep this id across retries, including manual retries from the queue.
    public string Id { get; } = Guid.NewGuid().ToString("N")[..12];
}
public record Transfer(double? Percent, string Message);

public static class Engine
{
    public const int SearchTimeoutMinutes = 6;
    const int SocketTimeoutSeconds = 90;
    static readonly string Tool = Path.Combine(AppContext.BaseDirectory, "tools", "yt-dlp.exe");
    public static readonly string? Bin = FindBin();

    static string? FindBin()
    {
#if STREAMDOCK_PORTABLE
        string[] paths = [Path.Combine(AppContext.BaseDirectory,"tools")];
#else
        var paths = new[] { Path.Combine(AppContext.BaseDirectory, "tools"), Environment.GetEnvironmentVariable("Path"),
            Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) };
#endif
        return string.Join(";", paths).Split(';').Select(p => p.Trim(' ', '"'))
            .FirstOrDefault(p => Path.IsPathFullyQualified(p) && File.Exists(Path.Combine(p,"ffmpeg.exe"))
                && File.Exists(Path.Combine(p,"ffprobe.exe")));
    }

    sealed class TemporaryFailure(string message) : IOException(message);

    static async Task<T> Retry<T>(Func<Task<T>> action, IProgress<Transfer>? progress, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++) {
            try { return await action(); }
            catch (TemporaryFailure ex) when (attempt < 3) {
                var delay = TimeSpan.FromSeconds(attempt * 2);
                progress?.Report(new(null, $"{ex.Message} Повтор {attempt}/2 через {delay.TotalSeconds} с…"));
                await Task.Delay(delay,token);
            }
        }
    }

    static async Task Run(string url, string[] args, Action<string> receive, CancellationToken token,
        string? referer, IProgress<Transfer>? progress)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(Tool)) throw new IOException("Не найден tools\\yt-dlp.exe. Проверьте папку приложения.");
        var start = new ProcessStartInfo(Tool) {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true,
            RedirectStandardError=true, StandardOutputEncoding=Encoding.UTF8, StandardErrorEncoding=Encoding.UTF8
        };
        foreach (var arg in new[] {"--ignore-config","--no-playlist","--playlist-items","1","--encoding","utf-8",
            "--no-color","--socket-timeout",SocketTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
            "--retries","3","--fragment-retries","3","--extractor-retries","2",
            "--retry-sleep","http:exp=1:4","--retry-sleep","fragment:exp=1:4","--no-cache-dir"})
            start.ArgumentList.Add(arg);
        if (Bin != null) { start.ArgumentList.Add("--ffmpeg-location"); start.ArgumentList.Add(Bin); }
#if STREAMDOCK_PORTABLE
        var node=Path.Combine(AppContext.BaseDirectory,"tools","node.exe");
        if (File.Exists(node)) {
            start.ArgumentList.Add("--js-runtimes");
            start.ArgumentList.Add("node:"+node);
        }
#endif
        if (referer != null) { start.ArgumentList.Add("--referer"); start.ArgumentList.Add(referer); }
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(url);
        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить yt-dlp.");
        void Stop() {
            try { if (!process.HasExited) process.Kill(true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        using var registration = token.Register(Stop);
        async Task<string> ReadErrors()
        {
            var tail = new Queue<string>();
            while (await process.StandardError.ReadLineAsync() is string line) {
                if (line.Contains("Retrying", StringComparison.OrdinalIgnoreCase))
                    progress?.Report(new(null, "Повторное подключение…"));
                if (tail.Count >= 12) tail.Dequeue();
                tail.Enqueue(line);
            }
            return string.Join("\n",tail);
        }
        var errors = ReadErrors();
        try {
            while (await process.StandardOutput.ReadLineAsync(token) is string line) receive(line);
            await process.WaitForExitAsync(token);
            var error = await errors;
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw Explain(error);
        }
        finally { Stop(); }
    }

    internal static IOException Explain(string error)
    {
        var lastError = error.Split('\n').LastOrDefault(s=>s.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase));
        if (lastError != null) error = lastError;
        bool Has(string s) => error.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("DRM")) return new("Видео защищено DRM. Загрузка недоступна.");
        if (Has("KeyError('sourceURL')")) return new("Не удалось прочитать этот вариант DASH. Попробуйте ссылку на страницу ролика или HLS.");
        if (Has("HTTP Error 403") || Has("captcha") || Has("not a bot"))
            return new("Доступ ограничен. Откройте плеер и пройдите проверку сайта, если она появится.");
        if (Has("HTTP Error 401") || Has("sign in")) return new("Сайт ограничил доступ. Возможно, нужна авторизация или ссылка устарела.");
        if (Has("HTTP Error 404")) return new("Страница или файл не найдены (404).");
        if (Has("HTTP Error 429")) return new("Сайт ограничил число запросов (429). Повторите позже.");
        if (Has("getaddrinfo") || Has("name resolution") || Has("resolve host"))
            return new TemporaryFailure("Не удалось найти сервер. Проверьте адрес и DNS.");
        if (Has("timed out") || Has("timeout")) return new TemporaryFailure("Истекло время ожидания ответа сервера.");
        if (Has("connection reset") || Has("connection aborted") || Has("connection refused") ||
            Has("remote end closed") || Has("unexpected eof") || Has("incomplete") || Has("10054") ||
            Has("bytes read") || Has("contenttooshort") || Has("network is unreachable"))
            return new TemporaryFailure("Соединение прервано. Проверьте подключение к сети.");
        if (Regex.IsMatch(error, @"HTTP Error (408|5\d\d)\b")) return new TemporaryFailure("Сервер временно недоступен.");
        if (Has("json") || Has("expecting value") || Has("unterminated string"))
            return new TemporaryFailure("Сайт вернул некорректные данные JSON. Проверьте ссылку в плеере.");
        if (Has("Unsupported URL") || Has("No video")) return new("Видео не найдено. Откройте плеер и запустите видео на сайте.");
        if (Has("Requested format")) return new("Выбранное качество или озвучка недоступны. Повторите поиск.");
        var last = error.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim();
        return new(string.IsNullOrEmpty(last) ? "Не удалось получить видео." : Regex.Replace(last,@"https?://\S+", "[ссылка]"));
    }

    static string? Field(JsonElement obj,string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) &&
        value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Array or JsonValueKind.Object) ? value.ToString() : null;

    public static bool IsWebUrl(string url) => !string.IsNullOrWhiteSpace(url) && !url.Any(char.IsControl) &&
        Uri.TryCreate(url,UriKind.Absolute,out var uri) &&
        uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.UserInfo.Length == 0;

    public static async Task<Media> Analyze(string url, CancellationToken token, string? referer = null,
        IProgress<Transfer>? progress = null)
    {
        if (!IsWebUrl(url) || (referer != null && !IsWebUrl(referer)))
            throw new ArgumentException("Введите ссылку, начинающуюся с https:// или http://");
        return await Retry(async () => {
            var lines = new List<string>();
            await Run(url, ["--dump-json","--skip-download"], lines.Add, token, referer, progress);
            return Parse(url,lines,referer);
        },progress,token);
    }

    internal static Media Parse(string url, IEnumerable<string> lines, string? referer = null)
    {
        foreach (var raw in lines) {
            var line = raw.Trim().TrimStart('\uFEFF').TrimStart();
            if (!line.StartsWith('{')) continue;
            try {
                using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth=128 });
                var obj = doc.RootElement;
                if (obj.TryGetProperty("formats",out var formats) && formats.ValueKind == JsonValueKind.Array &&
                    formats.EnumerateArray().Any(f => !string.IsNullOrEmpty(Field(f,"format_id")) || Field(f,"url") != null))
                    return FromJson(url, obj, referer);
                if (Field(obj,"url") is string direct && IsWebUrl(direct) && Field(obj,"id") != null)
                    return FromJson(url, obj, referer);
            }
            catch (JsonException) { /* A truncated or unrelated line can precede the actual record. */ }
        }
        throw new TemporaryFailure("Получен пустой или неполный ответ JSON. Проверьте ссылку в плеере.");
    }

    static Media FromJson(string url, JsonElement root, string? referer)
    {
        if (Field(root,"is_live") == "True") throw new IOException("Запись прямого эфира пока не поддерживается.");
        var voices = new List<Voice>();
        var options = new List<Choice>();
        bool audioOnly=Field(root,"vcodec")=="none";
        options.Add(new("Лучшее качество", Bin == null ? "b/b*" : "bv*+ba/b"));
        if (root.TryGetProperty("formats",out var formats) && formats.ValueKind == JsonValueKind.Array)
        {
            var usable = formats.EnumerateArray().Where(f => f.ValueKind==JsonValueKind.Object && Field(f,"has_drm")!="True").ToList();
            if (usable.Count==0) throw new IOException("Нет открытых форматов видео.");
            audioOnly=usable.All(f=>Field(f,"vcodec")=="none");
            var rows = usable.Where(f => Field(f,"vcodec") != "none"
                && (Bin != null || Field(f,"acodec") != "none")).ToArray();
            if (Bin != null) {
                foreach (var a in usable.Where(f => Field(f,"vcodec") == "none" && Field(f,"acodec") != "none")) {
                    var id=Field(a,"format_id");
                    if (id==null || !Regex.IsMatch(id,@"^[\p{L}\p{N}._-]+$")) continue;
                    var language=Field(a,"language");
                    var note=Field(a,"format_note");
                    // Track ids keep differently dubbed versions of the same language distinct.
                    if (language == null && (string.IsNullOrWhiteSpace(note) || note=="audio only")) continue;
                    var label=string.Join(" · ", new[]{language,note}.Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct());
                    voices.Add(new(label+"  ["+id+"]", "[format_id="+id+"]",true,note??language));
                }
            }
            foreach (var lang in rows.Where(f=>Field(f,"acodec")!="none").Select(f=>Field(f,"language")).Distinct())
                if (lang != null && Regex.IsMatch(lang,@"^[a-zA-Z0-9_-]+$"))
                    voices.Add(new(lang+" · со звуком","[language="+lang+"]",false,lang));
            foreach (var group in rows.GroupBy(f => int.TryParse(Field(f,"height"),out var h) ? h : 0)
                .Where(g => g.Key > 0).OrderByDescending(g => g.Key))
            {
                var h = group.Key;
                var selector = Bin == null ? $"b[height={h}]" : $"bv*[height={h}]+ba/b[height={h}]/bv[height={h}]";
                options.Add(new($"{h}p{Size(group.Last())}",selector,Height:h));
            }
            if (options.Count == 1 && rows.Length > 0)
                options[0] = options[0] with { Label="Лучшее качество"+Size(rows.Last()) };
        }
        if (audioOnly) options[0]=new("Только звук","ba/b");
        double.TryParse(Field(root,"duration"),NumberStyles.Float,CultureInfo.InvariantCulture,out double duration);
        return new(url,Field(root,"title") ?? new Uri(url).Host,options,voices,referer,
            Seconds:duration is >0 and <604800 ? Math.Max(1,(int)Math.Round(duration)) : 0, AudioOnly:audioOnly);
    }

    internal static string DurationLabel(int seconds) => seconds<=0 ? "" : seconds>=3600 ?
        $"{seconds/3600}:{seconds/60%60:00}:{seconds%60:00}" : $"{seconds/60}:{seconds%60:00}";

    public static Voice? MatchVoice(Media media,string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var matches=media.Voices.Where(v=>string.Equals(v.Name,label,StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count==1 ? matches[0] : null;
    }

    internal static string SelectFormat(Choice choice, Voice? voice, bool audioOnly)
    {
        if (voice == null) return audioOnly ? "ba/b" : choice.Selector;
        if (audioOnly) return (voice.Separate ? "ba" : "b")+voice.Filter;
        string height = choice.Height is int h ? $"[height={h}]" : "";
        if (!voice.Separate) return "b"+height+voice.Filter;
        var sound = "ba"+voice.Filter;
        return $"bv{height}+{sound}";
    }

    static string Size(JsonElement f)
    {
        if (Field(f,"acodec") == "none") return "";
        return double.TryParse(Field(f,"filesize") ?? Field(f,"filesize_approx"),CultureInfo.InvariantCulture,out var bytes)
            ? $" · ≈ {bytes/1048576:0.#} МБ" : "";
    }

    public static async Task<string> Download(Media media, Choice choice, string folder,
        IProgress<Transfer> progress, CancellationToken token, DownloadSettings? settings = null)
    {
        settings ??= new();
        bool convert=settings.Format!=OutputFormat.Auto;
        if (convert && Bin==null) throw new IOException("Для конвертации нужны FFmpeg и FFprobe.");
        if (convert && !settings.Format.IsAudio() && media.AudioOnly)
            throw new IOException("Источник содержит только звук. Выберите аудиоформат.");
        // A separate per-job folder keeps the raw file out of the way, including
        // when download and target have the same extension. Reuse it for retries.
        folder=Path.GetFullPath(folder);
        var staging=convert ? Path.Combine(folder,".streamdock-"+settings.Id) : folder;
        Directory.CreateDirectory(staging);
        var raw=await DownloadSource(media,choice,staging,progress,token,settings);
        if (!convert) return raw;
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(raw)),staging,StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileNameWithoutExtension(raw).EndsWith("["+settings.Id+"]",StringComparison.Ordinal))
            throw new IOException("Не удалось определить путь загруженного файла.");
        var output=await Transcoder.ConvertAsync(raw,folder,settings.Format,progress,token);
        try {
            File.Delete(raw);
            Directory.Delete(staging,recursive:false);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return output;
    }

    static async Task<string> DownloadSource(Media media, Choice choice, string folder,
        IProgress<Transfer> progress, CancellationToken token, DownloadSettings settings)
    {
        string prefix=Regex.Replace(media.CaptureLabel.Replace("·","-"),@"[^\p{L}\p{N}_+.-]+"," ").Trim(' ','.');
        if (prefix.Length>0) prefix=prefix[..Math.Min(prefix.Length,60)]+" - ";
        var args = new List<string> { "--windows-filenames","--no-overwrites","--continue","--part",
            "--abort-on-unavailable-fragments","--newline","--progress",
            "--progress-delta","0.3","--progress-template","download:P|%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s",
            "--print","after_move:F|%(filepath)s","--no-simulate","-f",SelectFormat(choice,settings.Voice,settings.Format.IsAudio() || media.AudioOnly),
            "-P",folder, "-o",prefix+"%(title).90s ["+settings.Id+"].%(ext)s" };
        if (settings.BytesPerSecond > 0) args.AddRange(["--limit-rate",settings.BytesPerSecond.ToString(CultureInfo.InvariantCulture),
            "--concurrent-fragments","1","--downloader","native"]);
        return await Retry(async () => {
            string? file = null;
            await Run(media.Url,args.ToArray(),ReadLine,token,media.Referer,progress);
            if (!File.Exists(file)) throw new IOException("Загрузка завершилась без выходного файла.");
            return file;

            void ReadLine(string line) {
                if (line.StartsWith("F|")) file = line[2..];
                if (!line.StartsWith("P|")) return;
                var parts = line.Split('|');
                if (parts.Length < 4) return;
                double? percent = double.TryParse(parts[1].Trim().TrimEnd('%'),CultureInfo.InvariantCulture,out var p) && double.IsFinite(p)
                    ? Math.Clamp(p,0,100) : null;
                string message = percent.HasValue ? $"{percent:0.#}%" : "Загрузка…";
                if (!parts[2].Contains("Unknown")) message += "   ·   "+parts[2].Trim();
                if (!parts[3].Contains("Unknown")) message += "   ·   осталось "+parts[3].Trim();
                progress.Report(new(percent, percent >= 100 ? "Обработка файла…" : message));
            }
        },progress,token);
    }
}
