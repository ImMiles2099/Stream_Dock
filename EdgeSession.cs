using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace StreamDock;

internal sealed record BrowserMessage(string? Url=null,string? Mime=null,string? Referer=null,
    string? Title=null,string? Message=null,bool? Ready=null,string? Domain=null,
    string? Master=null,string? Playlist=null,PlaybackInfo[]? Playback=null,long Size=0);

internal sealed class EdgeSession : IDisposable
{
    Process? process;
    bool stopped;

    public async Task Start(string url,Action<BrowserMessage> receive)
    {
        if (!Engine.IsWebUrl(url) || url.Contains('\n') || url.Contains('\r'))
            throw new ArgumentException("Некорректный адрес страницы.");
        var node=Path.Combine(AppContext.BaseDirectory,"tools","node.exe");
        if (!File.Exists(node)) {
            if (App.Portable) throw new IOException(@"Не найден tools\node.exe. Распакуйте весь архив Portable.");
            node = new[]{ Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\nodejs" }
                .Concat((Environment.GetEnvironmentVariable("PATH")??"").Split(';'))
                .Where(Path.IsPathFullyQualified).Select(p => Path.Combine(p,"node.exe")).FirstOrDefault(File.Exists);
        }
        if (node==null) throw new IOException("Для режима Edge нужен Node.js 20 или новее.");
        var script=Path.Combine(AppContext.BaseDirectory,"edge","player.cjs");
        if (!File.Exists(script)) throw new IOException("Не найден модуль edge\\player.cjs.");
        var start=new ProcessStartInfo(node) {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true,
            RedirectStandardOutput=true, StandardInputEncoding=new UTF8Encoding(false), StandardOutputEncoding=Encoding.UTF8
        };
        start.ArgumentList.Add(script);
        using var child=Process.Start(start) ?? throw new IOException("Не удалось запустить модуль Edge.");
        process=child;
        bool finished=false;
        try {
            await child.StandardInput.WriteLineAsync(url);
            while (await child.StandardOutput.ReadLineAsync() is string line) {
                if (stopped) continue;
                try {
                    if (JsonSerializer.Deserialize<BrowserMessage>(line) is { } item) {
                        finished=item.Ready==false;
                        receive(item);
                    }
                } catch (JsonException) { }
            }
            await child.WaitForExitAsync();
            if (!finished && !stopped) receive(new(Message:"Модуль Edge завершился. Проверьте Node.js и папку edge.", Ready:false));
        }
        finally { process=null; }
    }

    public void Send(string command)
    {
        if (process==null) return;
        try { process.StandardInput.WriteLine(command); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }

    public void Dispose()
    {
        if (stopped) return;
        stopped=true;
        Send("close");
        try { process?.StandardInput.Close(); }
        catch (IOException) { }
    }
}
