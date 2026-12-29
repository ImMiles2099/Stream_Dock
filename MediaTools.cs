using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace StreamDock;

internal static class MediaTools
{
    const string YtUrl = "https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe";
    const string YtHash = "4ECF269CF8D492DF9A1E5C8B52658A2B531BB18CB7739045229707FA3D8C76B6";
    // Archive and digest from the Gyan.FFmpeg 9.0.1 x64 WinGet manifest.
    const string FfUrl = "https://github.com/GyanD/codexffmpeg/releases/download/9.0.1/ffmpeg-9.0.1-full_build.zip";
    const string FfHash = "2E8E28AF97C2AE338CCEF92E36DA9B2A4CD21D0CAD9DDE093545606CB07F5B00";
    const int MB = 1024 * 1024;
    static readonly string[] FfNames = ["ffmpeg.exe", "ffprobe.exe"];

    internal static string[] Missing(string tools) =>
        FfNames.Prepend("yt-dlp.exe").Where(name => !File.Exists(Path.Combine(tools, name))).ToArray();

    static FileStream Temporary(string tools, FileOptions options = FileOptions.None) =>
        new(Path.Combine(tools, $".streamdock-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | options);

    static async Task Save(string tools, string name, Func<Stream, Task> write, CancellationToken ct)
    {
        var file = Temporary(tools);
        var path = file.Name;
        try {
            await using (file) await write(file);
            ct.ThrowIfCancellationRequested();
            File.Move(path, Path.Combine(tools, name), overwrite: false);
        }
        finally {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // Called only after the downloaded archive has passed the SHA-256 check.
    internal static async Task ExtractFFmpegAsync(Stream archive, string tools, IProgress<string> progress,
        CancellationToken ct)
    {
        archive.Position = 0;
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var name in FfNames) {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(Path.Combine(tools, name))) continue;
            progress.Report($"Распаковка {name}…");
            var entry = zip.GetEntry("ffmpeg-9.0.1-full_build/bin/" + name);
            if (entry == null || entry.Length is <= 0 or > 512 * MB)
                throw new IOException($"В архиве FFmpeg отсутствует или повреждён {name}.");
            await using var source = entry.Open();
            await Save(tools, name, file => source.CopyToAsync(file, ct), ct);
        }
    }

    internal static async Task InstallAsync(string tools, IProgress<string> progress, CancellationToken token,
        HttpClient? client = null)
    {
        token.ThrowIfCancellationRequested();
        var missing = Missing(tools);
        if (missing.Length == 0) return;
        Directory.CreateDirectory(tools);
        using var owned = client == null ? new HttpClient() : null;
        client ??= owned!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(20));
        var ct = timeout.Token;

        async Task Fetch(Stream target, string name, string url, string hash, int limit)
        {
            progress.Report($"Загрузка {name}…");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("StreamDock");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is { Scheme: not "https" })
                throw new IOException("Для загрузки компонентов требуется HTTPS.");
            var size = response.Content.Headers.ContentLength;
            if (size > limit) throw new IOException($"Слишком большой файл {name}.");
            var total = size is > 0 ? $" из {size / (double)MB:0.#}" : "";
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long bytes = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, ct)) != 0) {
                bytes += count;
                if (bytes > limit) throw new IOException($"Слишком большой файл {name}.");
                digest.AppendData(buffer, 0, count);
                await target.WriteAsync(buffer.AsMemory(0, count), ct);
                if (bytes / MB != (bytes - count) / MB)
                    progress.Report($"Загрузка {name} · {bytes / MB}{total} МБ");
            }
            if (Convert.ToHexString(digest.GetHashAndReset()) != hash)
                throw new IOException($"Контрольная сумма SHA-256 не совпадает. Файл {name} отклонён.");
        }

        try {
            if (missing.Contains("yt-dlp.exe"))
                await Save(tools, "yt-dlp.exe", file => Fetch(file, "yt-dlp", YtUrl, YtHash, 64 * MB), ct);
            if (missing.All(name => name == "yt-dlp.exe")) return;
            await using var archive = Temporary(tools, FileOptions.DeleteOnClose);
            await Fetch(archive, "FFmpeg", FfUrl, FfHash, 512 * MB);
            await ExtractFFmpegAsync(archive, tools, progress, ct);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) {
            throw new IOException("Истекло время ожидания загрузки компонентов. Попробуйте ещё раз.");
        }
    }
}
