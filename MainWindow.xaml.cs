using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Globalization;

namespace StreamDock;

public partial class MainWindow : Window
{
    readonly string settings = Path.Combine(App.DataDirectory,"folder.txt");
    CancellationTokenSource? search;
    Media? media;
    Choice? choice;
    Voice? voice;
    StreamLink? stream;
    bool userCancelled;
    string RateFile => Path.Combine(App.DataDirectory,"speed.txt");
    readonly Queue<Job> waiting = new();
    Job? active;
    bool closing;

    public MainWindow()
    {
        InitializeComponent();
        if (App.Portable) Title=Brand.Text="StreamDock Portable";
        Folder.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        try {
            if (File.Exists(settings)) {
                var saved=File.ReadAllText(settings).Trim();
                if (App.Portable && saved.StartsWith(@".\",StringComparison.Ordinal))
                    saved=Path.GetFullPath(saved,AppContext.BaseDirectory);
                if (Path.IsPathFullyQualified(saved) && Directory.Exists(saved)) Folder.Text=saved;
            }
            if (File.Exists(RateFile)) Rate.Text = File.ReadAllText(RateFile).Trim();
        } catch (Exception e) { Notice.Text = e.Message; }
        Status.Text = Engine.Bin == null ? "FFmpeg не найден · конвертация и объединение недоступны" : "●   FFmpeg подключён";
        Status.Foreground = (Brush)FindResource(Engine.Bin == null ? "Muted" : "Mint");
        OutputPicker.Changed += UpdateQuality;
        Loaded += (_,_) => {
            Url.Focus();
            if (Environment.GetCommandLineArgs() is [_, var mode, var page] && mode is "--player" or "--edge" && Engine.IsWebUrl(page)) {
                Url.Text=page;
                Dispatcher.InvokeAsync(()=>OpenPlayer(mode=="--edge" ? EdgePlayer : Player,new RoutedEventArgs()));
            }
        };
        Closing += (_,e) => {
            if (active != null && MessageBox.Show(this,"Прервать загрузки и выйти?","StreamDock",
                MessageBoxButton.YesNo,MessageBoxImage.Question) != MessageBoxResult.Yes) { e.Cancel = true; return; }
            closing = true;
            search?.Cancel();
            active?.Cancel.Cancel();
        };
    }

    internal static bool TryRate(string text, out long bytes)
    {
        bytes=0;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!decimal.TryParse(text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var mb)
            || mb>10000 || mb<0 || (mb>0 && mb<0.001m)) return false;
        bytes=(long)(mb*1048576);
        return true;
    }

    void RateChanged(object sender,TextChangedEventArgs e)
    {
        NoLimit.Visibility = Rate.Text.Length==0 ? Visibility.Visible : Visibility.Hidden;
        Rate.Foreground=TryRate(Rate.Text,out _) ? Brushes.White : Brushes.LightSalmon;
    }

    void StoreRate(object sender,RoutedEventArgs e)
    {
        if (!TryRate(Rate.Text,out _)) return;
        try {
            Directory.CreateDirectory(App.DataDirectory);
            File.WriteAllText(RateFile,Rate.Text.Trim());
        } catch (IOException) { Notice.Text="Не удалось запомнить лимит скорости."; }
          catch (UnauthorizedAccessException) { Notice.Text="Нет доступа к настройкам скорости."; }
    }

    void OpenPlayer(object sender,RoutedEventArgs e)
    {
        var link = Url.Text.Trim();
        if (!Engine.IsWebUrl(link)) { Notice.Text="Сначала вставьте ссылку на страницу с видео."; Url.Focus(); return; }
        var dialog = new PlayerWindow(link,sender==EdgePlayer) { Owner=this };
        if (dialog.ShowDialog()!=true || dialog.Selected==null) return;
        stream=dialog.Selected;
        Find(sender,e);
    }

    void Pick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title="Куда сохранять файлы?", InitialDirectory=Folder.Text };
        if (picker.ShowDialog(this) != true) return;
        Folder.Text = picker.FolderName;
        try {
            Directory.CreateDirectory(App.DataDirectory);
            var saved=Folder.Text;
            if (App.Portable && Path.EndsInDirectorySeparator(AppContext.BaseDirectory) &&
                (saved+Path.DirectorySeparatorChar).StartsWith(AppContext.BaseDirectory,StringComparison.OrdinalIgnoreCase))
                saved=@".\"+Path.GetRelativePath(AppContext.BaseDirectory,saved);
            File.WriteAllText(settings,saved);
        } catch (Exception ex) { Notice.Text = "Папка выбрана на один сеанс. "+ex.Message; }
    }

    void OpenFolder(object sender, RoutedEventArgs e) => ShowFolder(Folder.Text);
    void ShowFolder(string path, string? file=null)
    {
        try {
            Directory.CreateDirectory(path);
            var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"));
            if (file != null && File.Exists(file)) { info.ArgumentList.Add("/select,"); info.ArgumentList.Add(file); }
            else info.ArgumentList.Add(path);
            Process.Start(info);
        } catch (Exception ex) { MessageBox.Show(this,ex.Message,"StreamDock"); }
    }

    void Paste(object sender, RoutedEventArgs e)
    {
        try { Url.Text = Clipboard.GetText().Trim(); Url.Focus(); Url.CaretIndex = Url.Text.Length; }
        catch (Exception) { Notice.Text = "Буфер обмена занят. Попробуйте Ctrl+V."; }
    }

    void UrlChanged(object sender, TextChangedEventArgs e)
    {
        stream=null;
        Hint.Visibility = Url.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        media = null;
        choice = null;
        Result.Visibility = Visibility.Collapsed;
        Notice.Text = "Вставьте ссылку, чтобы увидеть доступные варианты качества.";
    }

    void OnKey(object sender,KeyEventArgs e)
    {
        if (e.Key == Key.Enter && search == null) Find(sender,e);
    }

    async void Find(object sender,RoutedEventArgs e)
    {
        if (search != null) { userCancelled=true; search.Cancel(); return; }
        userCancelled=false;
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(Engine.SearchTimeoutMinutes));
        search = cts;
        Search.Content = "Отменить";
        PasteButton.IsEnabled = false;
        Player.IsEnabled=EdgePlayer.IsEnabled=false;
        Url.IsReadOnly = true;
        Result.Visibility = Visibility.Collapsed;
        Notice.Text = "Ищу видео и проверяю доступные форматы…";
        try {
            var status = new Progress<Transfer>(p => { if (search==cts) Notice.Text=p.Message; });
            media = await Engine.Analyze(stream?.Url ?? Url.Text.Trim(),cts.Token,stream?.Referer,status);
            cts.Token.ThrowIfCancellationRequested();
            var selectedVoice=Engine.MatchVoice(media,stream?.Voice);
            if (stream!=null) {
                var name=string.IsNullOrWhiteSpace(stream.Title) ? media.Title : stream.Title;
                if (stream.Episode.Length>0) {
                    // Some series pages put the latest episode number in the page title.
                    name=System.Text.RegularExpressions.Regex.Replace(name,
                        @"\s*[-–—]?\s*\b\d{1,4}\s+[cс]ери[яи]\b.*$","",System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
                }
                var caption=media.Voices.Count==0 ? stream.Description : stream.EpisodeLabel;
                media=media with { Title=caption.Length>0 ? caption+"   ·   "+name : name, CaptureLabel=caption };
            }
            Notice.Text = media.Title;
            if (media.Voices.Count>0 && selectedVoice==null && !string.IsNullOrEmpty(stream?.Voice))
                Notice.Text=$"В плеере — {stream.Voice}. Проверьте дорожку перед загрузкой. "+media.Title;
            var duration=Engine.DurationLabel(media.Seconds>0 ? media.Seconds : stream?.Seconds??0);
            if (duration!="") Notice.Text=duration+"   ·   "+Notice.Text;
            VoiceButton.Visibility=media.Voices.Count>0 ? Visibility.Visible : Visibility.Collapsed;
            SetVoice(selectedVoice);
            SetChoice(media.Options.First());
            OutputPicker.Configure(true,Engine.Bin!=null && !media.AudioOnly,Engine.Bin!=null,OutputFormat.Auto);
            Result.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) { Notice.Text = userCancelled ? "Поиск остановлен." :
            $"Не удалось завершить поиск за {Engine.SearchTimeoutMinutes} минут. Повторите поиск."; }
        catch (Exception ex) { Notice.Text = ex.Message; }
        finally {
            search = null;
            PasteButton.IsEnabled = true;
            Player.IsEnabled=EdgePlayer.IsEnabled=true;
            Url.IsReadOnly = false;
            Search.Content = "Найти видео";
        }
    }

    void SetVoice(Voice? value)
    {
        voice=value;
        VoiceName.Text=value?.Label ?? "Озвучка · авто";
        VoiceButton.ToolTip=VoiceName.Text;
    }

    void PickVoice(object sender,RoutedEventArgs e)
    {
        if (media==null) return;
        var menu = new ContextMenu { PlacementTarget=VoiceButton, Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MinWidth=VoiceButton.ActualWidth, FontSize=14 };
        foreach (var item in media.Voices.Cast<Voice?>().Prepend(null)) {
            var entry = new MenuItem { Header=new TextBlock {Text=item?.Label ?? "Озвучка · авто"}, IsChecked=voice==item, Padding=new Thickness(10,7,10,7) };
            entry.Click += (_,_) => SetVoice(item);
            menu.Items.Add(entry);
        }
        menu.IsOpen=true;
    }

    void SetChoice(Choice value) { choice=value; UpdateQuality(); }
    void UpdateQuality()
    {
        bool audioOnly=OutputPicker.Selected.IsAudio() || media?.AudioOnly==true;
        Quality.IsEnabled=!audioOnly;
        Selection.Text=audioOnly ? "Только звук" : choice?.Label ?? "";
    }
    void Choose(object sender,RoutedEventArgs e)
    {
        if (media == null) return;
        var menu = new ContextMenu { PlacementTarget=Quality, Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MinWidth=Quality.ActualWidth, FontSize=14 };
        foreach (var item in media.Options) {
            var entry = new MenuItem { Header=item.Label, IsChecked=choice == item, Padding=new Thickness(10,7,10,7) };
            entry.Click += (_,_) => SetChoice(item);
            menu.Items.Add(entry);
        }
        menu.IsOpen=true;
    }

    sealed class Job(Media media, Choice choice, string folder, DownloadSettings options)
    {
        public readonly DownloadSettings Options=options;
        public readonly Media Media = media;
        public readonly Choice Choice = choice;
        public readonly string Folder = folder;
        public readonly CancellationTokenSource Cancel = new();
        public readonly TextBlock Detail = new() {FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis};
        public readonly Button Action = new() {Content="Отменить",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(18,0,0,0)};
        public readonly ProgressBar Bar = new() {Height=4,BorderThickness=new Thickness(0),Margin=new Thickness(0,10,0,0)};
        public bool Done;
        public string? File;
    }

    void Enqueue(object sender,RoutedEventArgs e)
    {
        if (media == null || choice == null) return;
        if (!TryRate(Rate.Text,out var limit)) {
            Notice.Text="Укажите лимит от 0,001 до 10 000 МБ/с или оставьте поле пустым.";
            Rate.Focus(); return;
        }
        var selected=media;
        if (stream!=null && !string.IsNullOrWhiteSpace(voice?.Name))
            selected=media with { CaptureLabel=string.Join(" · ", new[]{media.CaptureLabel,voice.Name}.Where(s=>!string.IsNullOrWhiteSpace(s))) };
        AddJob(new Job(selected,choice,Folder.Text,new(limit,voice,OutputPicker.Selected)));
        Url.Clear();
        Url.Focus();
    }

    void AddJob(Job job)
    {
        var media=job.Media;
        var choice=job.Choice;
        var panel = new DockPanel();
        DockPanel.SetDock(job.Action,Dock.Right);
        panel.Children.Add(job.Action);
        var body = new StackPanel();
        var caption=media.Title;
        if (job.Options.Format!=OutputFormat.Auto) caption+="   ·   "+job.Options.Format.Label();
        if (job.Options.Voice!=null) caption+="   ·   "+job.Options.Voice.Label;
        if (job.Options.BytesPerSecond>0) caption+=$"   ·   до {job.Options.BytesPerSecond/1048576d:0.###} МБ/с";
        body.Children.Add(new TextBlock {Text=caption, ToolTip=caption, FontWeight=FontWeights.SemiBold,
            TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,0,0,4)});
        job.Detail.Foreground = (Brush)FindResource("Muted");
        job.Detail.Text = (job.Options.Format.IsAudio() ? "Только звук" : choice.Label)+"   ·   В очереди";
        job.Bar.Foreground = (Brush)FindResource("Mint");
        job.Bar.Background = Background;
        body.Children.Add(job.Detail);
        body.Children.Add(job.Bar);
        panel.Children.Add(body);
        var card = new Border { Child=panel,Tag=job,Style=(Style)FindResource("Card"),Padding=new Thickness(18,14,18,14),Margin=new Thickness(0,0,0,10) };
        job.Action.Click += (_,_) => {
            if (job.File != null) ShowFolder(job.Folder,job.File);
            else if (!job.Done) {
                job.Cancel.Cancel();
                job.Action.IsEnabled=false;
                if (job != active) Finish(job,"Отменено");
            } else {
                if (!TryRate(Rate.Text,out var limit)) { Rate.Focus(); Notice.Text="Исправьте лимит скорости или очистите поле."; return; }
                Rows.Children.Remove(card);
                AddJob(new Job(media,choice,job.Folder,job.Options with { BytesPerSecond=limit }));
            }
        };
        Rows.Children.Insert(0,card);
        UpdateCount();
        waiting.Enqueue(job);
        _ = Drain();
    }

    void UpdateCount()
    {
        Count.Text = Rows.Children.Count.ToString();
        Empty.Visibility = Rows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Clear(object sender,RoutedEventArgs e)
    {
        for (int i=Rows.Children.Count-1;i>=0;i--)
            if (Rows.Children[i] is Border { Tag: Job { Done:true } }) Rows.Children.RemoveAt(i);
        UpdateCount();
    }

    void Finish(Job job,string message)
    {
        job.Done=true;
        job.Bar.IsIndeterminate=false;
        job.Bar.Value=job.File == null ? 0 : 100;
        job.Detail.Text=message;
        job.Detail.ToolTip=job.File ?? message;
        job.Action.Content=job.File == null ? "Повторить" : "В папке";
        job.Action.IsEnabled=true;
        job.Cancel.Dispose();
    }

    async Task Drain()
    {
        if (active != null) return;
        while (!closing && waiting.TryDequeue(out var job)) {
            if (job.Done) continue;
            active=job;
            job.Bar.IsIndeterminate=true;
            job.Detail.Text=(job.Options.Format.IsAudio() ? "Только звук" : job.Choice.Label)+"   ·   Подключение…";
            var progress = new Progress<Transfer>(p => {
                if (job.Done) return;
                job.Bar.IsIndeterminate = p.Percent == null;
                job.Bar.Value=p.Percent ?? 0;
                job.Detail.Text=p.Message;
            });
            try {
                job.File = await Engine.Download(job.Media,job.Choice,job.Folder,progress,job.Cancel.Token,job.Options);
                Finish(job,"Готово   ·   "+Path.GetFileName(job.File));
            }
            catch (OperationCanceledException) { Finish(job,"Отменено"); }
            catch (Exception ex) { job.Detail.Foreground=Brushes.LightSalmon; Finish(job,ex.Message); }
            finally { active=null; }
        }
    }
}
