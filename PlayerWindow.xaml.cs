using Microsoft.Web.WebView2.Core;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Windows.Threading;

namespace StreamDock;

public partial class PlayerWindow : Window
{
    readonly string page;
    bool closed;
    readonly bool inEdge;
    EdgeSession? edge;
    ulong navigation;
    int retries;
    bool canRetry;
    bool waitingForInitialPage;
    bool userPicked, programmatic, scanning;
    readonly StreamCatalog catalog=new();
    readonly ObservableCollection<StreamLink> visibleLinks=new();
    readonly DispatcherTimer timer=new() {Interval=TimeSpan.FromMilliseconds(550)};
    string probe="";
    int generation;
    readonly HashSet<CoreWebView2Frame> frames=new();
    public StreamLink? Selected { get; private set; }

    public PlayerWindow(string page,bool inEdge=false)
    {
        InitializeComponent();
        this.page=page;
        this.inEdge=inEdge;
        if (inEdge) {
            Title="Потоки из Edge · StreamDock";
            Browser.Visibility=Visibility.Collapsed;
            EdgePanel.Visibility=Visibility.Visible;
            Width=900; Height=455; MinHeight=435;
            Tip.Text="Запустите видео в открывшемся окне Edge и вернитесь сюда, чтобы выбрать поток.";
            Locate.Content="К окну Edge";
            Locate.ToolTip="Вернуться к запущенному окну Edge";
        }
        Domain.Text=new Uri(page).Authority;
        Streams.ItemsSource=visibleLinks;
        Streams.SelectionChanged+=(_,_)=>{
            if (!programmatic && Streams.SelectedItem!=null) {
                userPicked=Streams.SelectedItem!=catalog.Active;
                ShowCurrent();
            }
        };
        timer.Tick+=Poll;
        Loaded+=Start;
        Closed+=(_,_)=> {
            closed=true;
            timer.Stop();
            frames.Clear();
            edge?.Dispose();
            Browser.Dispose();
        };
    }

    async void Start(object sender, RoutedEventArgs e)
    {
        Loaded-=Start;
        if (inEdge) {
            edge=new EdgeSession();
            try {
                await edge.Start(page, item=>{
                    if (closed) return;
                    if (item.Domain!=null) {
                        Domain.Text=item.Domain;
                        Reset("Жду запуска видео в Edge…");
                    }
                    if (item.Url!=null) AddStream(item.Url,item.Mime??"",item.Referer,item.Title??"",item.Size);
                    else if (item.Title!=null) catalog.PageTitle(item.Title);
                    if (item.Master!=null && item.Playlist!=null) RegisterManifest(item.Master,item.Playlist);
                    if (item.Playback!=null) UpdatePlayback(item.Playback);
                    if (item.Message!=null && Streams.Items.Count==0) Info.Text=item.Message;
                    if (item.Ready.HasValue) Refresh.IsEnabled=Locate.IsEnabled=item.Ready.Value;
                });
            }
            catch (Exception ex) { if (!closed) Info.Text="Не удалось запустить Edge. "+ex.Message; }
            return;
        }
        try {
            var env=await CoreWebView2Environment.CreateAsync(userDataFolder:App.WebViewDirectory);
            if (closed) return;
            var options=env.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled=true;
            await Browser.EnsureCoreWebView2Async(env,options);
            if (closed) return;
            var core=Browser.CoreWebView2;
            core.Settings.IsPasswordAutosaveEnabled=false;
            core.Settings.IsGeneralAutofillEnabled=false;
            core.Settings.IsWebMessageEnabled=false;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.AreDefaultScriptDialogsEnabled=false;
            core.NewWindowRequested+=(_,args)=>args.Handled=true;
            core.PermissionRequested+=(_,args)=> {
                if (args.PermissionKind!=CoreWebView2PermissionKind.Autoplay)
                    args.State=CoreWebView2PermissionState.Deny;
            };
            core.DownloadStarting+=(_,args)=>args.Cancel=true;
            core.LaunchingExternalUriScheme+=(_,args)=>args.Cancel=true;
            core.NavigationStarting+=(_,args)=> {
                if (!Engine.IsWebUrl(args.Uri)) { args.Cancel=true; return; }
                // Only repeat our own initial GET, never a site form or a later user navigation.
                canRetry=(waitingForInitialPage || canRetry && navigation==args.NavigationId)
                    && new Uri(args.Uri)==new Uri(page);
                navigation=args.NavigationId;
                waitingForInitialPage=false;
                Domain.Text=new Uri(args.Uri).Authority;
                Reset("Открываю страницу…");
            };
            core.NavigationCompleted+=PageLoaded;
            core.DocumentTitleChanged+=(_,_)=>{ if (!closed) catalog.PageTitle(core.DocumentTitle); };
            core.FrameCreated+=(_,e)=>WatchFrame(e.Frame);
            core.WebResourceResponseReceived+=Observe;
            probe="("+File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"edge","probe.js"))+")()";
            timer.Start();
            Refresh.IsEnabled=Locate.IsEnabled=true;
            Navigate();
        }
        catch (WebView2RuntimeNotFoundException) {
            if (!closed) Info.Text="Не найден Microsoft Edge WebView2 Runtime. Установите его или выберите «Открыть в Edge».";
        }
        catch (Exception ex) { if (!closed) Info.Text="Не удалось открыть WebView2. "+ex.Message; }
    }

    void Navigate()
    {
        if (closed) return;
        waitingForInitialPage=true;
        Browser.CoreWebView2.Navigate(page);
    }

    async void PageLoaded(object? sender,CoreWebView2NavigationCompletedEventArgs args)
    {
        if (closed || args.NavigationId!=navigation || Streams.Items.Count!=0) return;
        ulong id=navigation;
        var status=args.HttpStatusCode;
        var error=args.WebErrorStatus;
        bool transient=status is 408 or 502 or 503 or 504 || (status==0 && error is
            CoreWebView2WebErrorStatus.Timeout or CoreWebView2WebErrorStatus.ConnectionReset or
            CoreWebView2WebErrorStatus.ServerUnreachable or CoreWebView2WebErrorStatus.CannotConnect);
        if (transient && canRetry && retries<2) {
            retries++;
            Info.Text=$"Сервер не ответил. Повторное подключение {retries}/2…";
            await Task.Delay(TimeSpan.FromSeconds(2*retries));
            if (!closed && id==navigation && Streams.Items.Count==0) Navigate();
            return;
        }
        Info.Text=status==403 ? "Если сайт просит подтвердить «Я не робот», пройдите проверку в этом окне. Без неё доступ может быть закрыт (403)." :
            status>=400 ? $"Сайт вернул HTTP {status}. Проверьте доступ к странице." :
            !args.IsSuccess ? "Не удалось открыть страницу. Проверьте подключение и нажмите «Обновить»." :
            "Жду запуска видео. Если плеер не появился, нажмите «К видео».";
        if (!args.IsSuccess || status>=400) return;
        await Task.Delay(900);
        if (!closed && id==navigation && Streams.Items.Count==0) await LocateVideo(false);
    }

    void WatchFrame(CoreWebView2Frame frame)
    {
        frames.Add(frame);
        frame.Destroyed+=(_,_)=>frames.Remove(frame);
        frame.FrameCreated+=(_,e)=>WatchFrame(e.Frame);
    }

    async void LocatePlayer(object sender,RoutedEventArgs e)
    {
        if (edge!=null) { edge.Send("focus"); return; }
        await LocateVideo(true);
    }

    // Let the site's own tab and intersection handlers load the active embed first.
    // Only on explicit request fill a visible lazy frame with its declared source.
    async Task LocateVideo(bool manual)
    {
        const string script="""
        (manual => {
          if (!manual && window.scrollY > 50) return 'skip';
          const visible = el => el.offsetWidth >= 240 && el.offsetHeight >= 100 &&
             getComputedStyle(el).visibility !== 'hidden';
          const candidates = [...document.querySelectorAll('video,video-player,iframe')].filter(visible);
          const named = candidates.find(el=>el.tagName==='VIDEO' ||
             /плеер|player|video/i.test([el.title,el.id,el.className,el.src].join(' ')));
          const box = document.querySelector('.dooplay_player,[id="player"],[class*="__player "],[class*="video-player"]');
          const target = named || (box && box.offsetWidth ? box : candidates[0]);
          if (!target) return 'missing';
          target.scrollIntoView({block:'center'});
          const frame = target.tagName==='IFRAME' ? target : [...target.querySelectorAll('iframe')].find(visible);
          if (frame) {
            if (frame.loading==='lazy') frame.loading='eager';
            const src=frame.dataset.src || frame.dataset.lazySrc;
            if (manual && src && !frame.srcdoc && (!frame.getAttribute('src') || frame.src==='about:blank')) {
              const next=new URL(src,document.baseURI);
              if (/^https?:$/.test(next.protocol) && !next.username && !next.password) frame.src=next.href;
            }
          }
          return target.offsetHeight<20 && !frame ? 'empty' : 'visible';
        })
        """;
        var id=navigation;
        try {
            var result=await Browser.ExecuteScriptAsync(script+(manual ? "(true)" : "(false)"));
            if (closed || navigation!=id || Streams.Items.Count>0) return;
            if (result=="\"empty\"" || result=="\"missing\"") {
                if (manual || result=="\"empty\"") Info.Text="Плеер ещё не появился. Выберите другую вкладку плеера или попробуйте «Открыть в Edge».";
            } else if (manual) {
                Info.Text="Выберите источник на сайте и нажмите воспроизведение.";
            }
            if (!manual) return;
            // Repeat in nested frames, which can load their own players lazily.
            foreach (var frame in frames.ToArray()) {
                if (closed || navigation!=id) return;
                try {
                    if (frame.IsDestroyed()==0) await frame.ExecuteScriptAsync(script+"(true)");
                } catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
            }
        } catch (Exception ex) when (ex is COMException or InvalidOperationException) {
            if (!closed && manual) Info.Text="Страница ещё загружается. Повторите после загрузки.";
        }
    }

    internal static string? Kind(Uri uri, string mime)
    {
        string path=uri.AbsolutePath.ToLowerInvariant();
        if (Path.GetFileName(path) is "_blank.mp4" or "blank.mp4") return null;
        mime=mime.Split(';')[0].Trim().ToLowerInvariant();
        if (mime.Contains("mpegurl") || path.EndsWith(".m3u8")) return "HLS";
        if (mime=="application/dash+xml" || path.EndsWith(".mpd")) return "DASH";
        if (Regex.IsMatch(path,@"\.(m4s|ts|m4a|cmfv|cmfa)$|(?:^|/)(?:seg(?:ment)?|chunk|frag(?:ment)?|init)(?:[-_.]?[a-z]?\d+)*\.(mp4|webm)$")) return null;
        if (mime=="video/mp4" || path.EndsWith(".mp4")) return "MP4";
        if (mime=="video/webm" || path.EndsWith(".webm")) return "WebM";
        return null;
    }

    async void Observe(object? sender,CoreWebView2WebResourceResponseReceivedEventArgs args)
    {
        if (closed) return;
        try {
            if (args.Response.StatusCode is not (200 or 206) || args.Request.Method!="GET" ||
                !Engine.IsWebUrl(args.Request.Uri)) return;
            var headers=args.Response.Headers;
            string mime=headers.Contains("Content-Type") ? headers.GetHeader("Content-Type") : "";
            string? referer=args.Request.Headers.Contains("Referer") ? args.Request.Headers.GetHeader("Referer") : null;
            string url=args.Request.Uri;
            long length=0;
            if (headers.Contains("Content-Length")) long.TryParse(headers.GetHeader("Content-Length"),out length);
            long size=length;
            if (headers.Contains("Content-Range")) long.TryParse(headers.GetHeader("Content-Range").Split('/').Last(),out size);
            var kind=AddStream(url,mime,referer,Browser.CoreWebView2.DocumentTitle,size);
            if (kind is not ("HLS" or "DASH") || length>StreamManifest.Limit) return;
            var version=generation;
            using var body=await args.Response.GetContentAsync();
            if (body==null || closed || version!=generation) return;
            using var reader=new StreamReader(body);
            var buffer=new char[StreamManifest.Limit+1];
            int count=await reader.ReadBlockAsync(buffer,0,buffer.Length);
            if (!closed && version==generation && count<buffer.Length)
                RegisterManifest(url,new string(buffer,0,count));
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or UriFormatException or IOException or NotSupportedException or OperationCanceledException) { }
    }

    async void Poll(object? sender,EventArgs e)
    {
        if (closed || scanning || catalog.Links.Count==0) return;
        scanning=true;
        var version=generation;
        try {
            async Task<PlaybackInfo[]?> Read(CoreWebView2Frame? frame)
            {
                try {
                    if (frame!=null && frame.IsDestroyed()!=0) return null;
                    var json=await (frame==null ? Browser.ExecuteScriptAsync(probe) : frame.ExecuteScriptAsync(probe));
                    return JsonSerializer.Deserialize<PlaybackInfo[]>(json);
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or JsonException or ArgumentException or OperationCanceledException) { return null; }
            }
            var tasks=frames.ToArray().Select(f=>Read(f)).Append(Read(null));
            var samples=await Task.WhenAll(tasks);
            if (closed || generation!=version) return;
            UpdatePlayback(samples.OfType<PlaybackInfo[]>().SelectMany(s=>s));
        }
        finally { scanning=false; }
    }

    void SelectLink(StreamLink? link)
    {
        programmatic=true;
        try { Streams.SelectedItem=link; }
        finally { programmatic=false; }
    }

    void RegisterManifest(string url,string playlist)
    {
        var replacement=catalog.RegisterManifest(url,playlist,Streams.SelectedItem as StreamLink);
        ShowCurrent(replacement);
    }

    void UpdatePlayback(IEnumerable<PlaybackInfo> samples)
    {
        if (catalog.Links.Count==0) return;
        catalog.Observe(samples,userPicked ? Streams.SelectedItem as StreamLink : null);
        ShowCurrent();
    }

    void ToggleAll(object sender,RoutedEventArgs e)
    {
        if (ShowAll.IsChecked!=true && Streams.SelectedItem is StreamLink selected && !catalog.Primary(null).Contains(selected))
            userPicked=false;
        ShowCurrent();
    }

    void ShowCurrent(StreamLink? replacement=null)
    {
        var current=catalog.Active;
        var selected=replacement??Streams.SelectedItem as StreamLink;
        var main=catalog.Primary(userPicked && ShowAll.IsChecked!=true ? selected : null);
        var hidden=catalog.Links.Count-main.Count;
        if (hidden==0) ShowAll.IsChecked=false;
        ShowAll.Visibility=hidden>0 ? Visibility.Visible : Visibility.Collapsed;
        ShowAll.Content=$"Показать остальные ({hidden})";
        var target=ShowAll.IsChecked==true ? catalog.Links : main;
        programmatic=true;
        try {
            for (int i=visibleLinks.Count-1;i>=0;i--)
                if (!target.Contains(visibleLinks[i])) visibleLinks.RemoveAt(i);
            for (int i=0;i<target.Count;i++)
                if (i>=visibleLinks.Count || target[i]!=visibleLinks[i]) visibleLinks.Insert(i,target[i]);
        } finally { programmatic=false; }
        if (selected==null || !target.Contains(selected)) { userPicked=false; selected=null; }
        if (!userPicked && !Streams.IsDropDownOpen) {
            selected=current??main.OrderByDescending(x=>x.Seconds>0)
                .ThenByDescending(x=>x.IsPlaylist).ThenByDescending(x=>x.Seconds).FirstOrDefault();
        }
        if (selected!=Streams.SelectedItem) SelectLink(selected);
        Use.IsEnabled=selected!=null;
        Follow.IsEnabled=current!=null && (userPicked || current!=Streams.SelectedItem);
        NowPlaying.Visibility=catalog.Links.Count==0 ? Visibility.Collapsed : Visibility.Visible;
        PlaybackState.Text=current?.State??"Определяю поток";
        ActiveText.Text=current?.Summary??(main.Count==0 ? "Жду основное видео" : "Запустите видео или выберите поток из списка");
        if (catalog.Links.Count>0) Info.Text=$"Потоков — {target.Count}. "+
            (userPicked ? "Выбор закреплён вручную." : current==null ?
            "Прочерк означает, что длительность пока неизвестна." : "Выбор следует за плеером.");
    }

    void FollowPlayer(object sender,RoutedEventArgs e)
    {
        if (catalog.Active==null) return;
        userPicked=false;
        SelectLink(catalog.Active);
        ShowCurrent();
    }

    string? AddStream(string url,string mime,string? referer,string title,long size)
    {
        if (closed || !Engine.IsWebUrl(url)) return null;
        var uri=new Uri(url);
        var kind=Kind(uri,mime);
        if (kind==null) return null;
        if (referer!=null && !Engine.IsWebUrl(referer)) referer=null;
        var link=catalog.Add(url,referer,title,kind,size,Streams.SelectedItem as StreamLink);
        if (link==null) return kind;
        ShowCurrent();
        return kind;
    }

    void Reload(object sender,RoutedEventArgs e)
    {
        retries=0;
        if (edge!=null) { Reset("Обновляю страницу…"); edge.Send("reload"); }
        else Navigate();
    }
    void Clear(object sender,RoutedEventArgs e) => Reset("Выберите нужную озвучку и запустите видео заново.");
    void Reset(string message)
    {
        generation++;
        catalog.Clear();
        userPicked=false;
        ShowCurrent();
        Use.IsEnabled=false;
        Info.Text=message;
    }

    void Accept(object sender,RoutedEventArgs e)
    {
        if (Streams.SelectedItem is not StreamLink selected) return;
        Selected=selected;
        DialogResult=true;
    }
}
