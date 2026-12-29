using System.IO.Compression;
using System.Net;
using System.Net.Http;
using StreamDock;

internal static class MediaToolsTests
{
    sealed class LocalHandler(Func<Uri, HttpContent> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri;
            if (uri is not { Scheme: "https", Host: "github.com" }) throw new Exception("Unexpected tool URL");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                RequestMessage = request, Content = reply(uri)
            });
        }
    }

    sealed class Reports(Action callback) : IProgress<string>
    {
        public void Report(string value) => callback();
    }

    internal static async Task Run(CancellationToken token)
    {
        var folder = Directory.CreateDirectory(Path.Combine(".test", "tools-" + Guid.NewGuid().ToString("N"))).FullName;
        var yt = Path.Combine(AppContext.BaseDirectory, "tools", "yt-dlp.exe");
        var ffmpeg = Path.Combine(folder, "ffmpeg.exe");
        var probe = Path.Combine(folder, "ffprobe.exe");
        var progress = new Reports(() => { });
        void CheckFiles(int count)
        {
            if (Directory.GetFileSystemEntries(folder).Length != count || File.ReadAllText(ffmpeg) != "original")
                throw new Exception("Unexpected file, leftover temporary file or overwritten FFmpeg");
        }
        async Task Reject(HttpClient client)
        {
            try {
                await MediaTools.InstallAsync(folder, progress, token, client);
                throw new Exception("Invalid download accepted");
            } catch (IOException e) when (e.Message.Contains("SHA-256")) { }
        }

        File.WriteAllText(ffmpeg, "original");
        using var bad = new HttpClient(new LocalHandler(_ => new ByteArrayContent([0])));
        await Reject(bad);
        CheckFiles(1);

        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true)) {
            foreach (var name in new[] { "ffmpeg.exe", "ffprobe.exe", "ffplay.exe", "other.txt" }) {
                using var output = new StreamWriter(zip.CreateEntry("ffmpeg-9.0.1-full_build/bin/" + name).Open());
                output.Write(name);
            }
        }
        using var local = new HttpClient(new LocalHandler(uri => uri.AbsolutePath switch {
            var p when p.EndsWith("/yt-dlp.exe") => new StreamContent(File.OpenRead(yt)),
            var p when p.EndsWith("-full_build.zip") => new ByteArrayContent(archive.ToArray()),
            _ => throw new Exception("Unexpected download")
        }));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        int reports = 0;
        var cancel = new Reports(() => { if (++reports == 2) stop.Cancel(); });
        try {
            await MediaTools.InstallAsync(folder, cancel, stop.Token, local);
            throw new Exception("Installer ignored cancellation");
        } catch (OperationCanceledException) when (!token.IsCancellationRequested && stop.IsCancellationRequested) { }
        CheckFiles(1);

        // A valid yt-dlp should survive rejection of a well-formed ZIP with the wrong digest.
        await Reject(local);
        CheckFiles(2);
        if (!MediaTools.Missing(folder).SequenceEqual(["ffprobe.exe"])) throw new Exception("Missing yt-dlp");
        await MediaTools.ExtractFFmpegAsync(archive, folder, progress, token);
        CheckFiles(3);
        if (File.ReadAllText(probe) != "ffprobe.exe") throw new Exception("Wrong ZIP entry");
        using var offline = new HttpClient(new LocalHandler(_ => throw new Exception("Redundant download")));
        await MediaTools.InstallAsync(folder, progress, token, offline);
        foreach (var name in new[] { "yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe" }) File.Delete(Path.Combine(folder, name));
        Directory.Delete(folder);
        Console.WriteLine("OK tool checksums, cancellation, cleanup, selective ZIP extraction and existing files");
    }
}
