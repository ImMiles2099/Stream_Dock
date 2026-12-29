using System.Windows;

namespace StreamDock;

public partial class SetupWindow : Window
{
    readonly string folder;
    CancellationTokenSource? active;

    public SetupWindow(string folder)
    {
        this.folder=folder;
        InitializeComponent();
        Files.Text=string.Join(", ",MediaTools.Missing(folder));
        Closing+=(_,e)=>{
            if (active==null) return;
            e.Cancel=true;
            active.Cancel();
        };
    }

    void CancelSetup(object sender,RoutedEventArgs e) => Close();

    async void InstallTools(object sender,RoutedEventArgs e)
    {
        if (active!=null) return;
        Install.IsEnabled=false;
        Cancel.Content="Отменить";
        using var cts=new CancellationTokenSource();
        active=cts;
        var progress=new Progress<string>(text=>{ if (active==cts) Info.Text=text; });
        bool done=false;
        try {
            await MediaTools.InstallAsync(folder,progress,cts.Token);
            done=MediaTools.Missing(folder).Length==0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) {
            Info.Text="Не удалось установить компоненты. "+ex.Message;
        }
        finally {
            active=null;
            Install.IsEnabled=true;
            Install.Content="Повторить";
            Cancel.Content="Выйти";
            Files.Text=string.Join(", ",MediaTools.Missing(folder));
        }
        if (cts.IsCancellationRequested || done) DialogResult=done && !cts.IsCancellationRequested;
    }
}
