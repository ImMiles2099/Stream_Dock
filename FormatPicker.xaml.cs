using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace StreamDock;

public partial class FormatPicker : UserControl
{
    readonly Dictionary<OutputFormat,Button> buttons=new();
    public OutputFormat Selected { get; private set; }
    public event Action? Changed;

    public FormatPicker()
    {
        InitializeComponent();
        foreach (var format in Enum.GetValues<OutputFormat>()) {
            var row=new DockPanel();
            row.Children.Add(new TextBlock { Text=format.Label(), FontWeight=FontWeights.SemiBold, Width=56 });
            row.Children.Add(new TextBlock { Text=format.Details(), Foreground=Brushes.LightSteelBlue, FontSize=12,
                VerticalAlignment=VerticalAlignment.Center, HorizontalAlignment=HorizontalAlignment.Right });
            var button=new Button { Content=row,Style=(Style)FindResource("Option") };
            AutomationProperties.SetName(button,format.Label());
            AutomationProperties.SetAutomationId(button,"Format"+format);
            button.Click+=(_,_)=> { Select(format); Menu.IsOpen=false; Toggle.Focus(); };
            var group=format==OutputFormat.Auto ? DefaultOptions : format.IsAudio() ? Sounds : Videos;
            group.Children.Add(button);
            buttons[format]=button;
        }
        Select(OutputFormat.Auto);
    }

    public void Configure(bool allowAuto,bool video,bool audio,OutputFormat preferred)
    {
        DefaultOptions.Visibility=allowAuto ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (format,button) in buttons)
            button.IsEnabled=format==OutputFormat.Auto ? allowAuto : format.IsAudio() ? audio : video;
        IsEnabled=allowAuto || video || audio;
        if (!IsEnabled) return;
        Select(buttons[preferred].IsEnabled ? preferred : audio ? OutputFormat.MP3 : OutputFormat.MP4);
    }

    void Select(OutputFormat format)
    {
        Selected=format;
        Current.Text=format.Label();
        Toggle.ToolTip=format.Details();
        AutomationProperties.SetName(Toggle,"Формат · "+format.Label());
        Changed?.Invoke();
    }

    void Opened(object sender,EventArgs e)
    {
        foreach (var (format,button) in buttons) {
            button.Background=Selected==format ? new SolidColorBrush(Color.FromRgb(37,76,75)) : Brushes.Transparent;
            button.Foreground=Selected==format ? Brushes.Aquamarine : Brushes.White;
        }
        buttons[Selected].Focus();
    }

    void KeyPressed(object sender,KeyEventArgs e)
    {
        if (e.Key!=Key.Escape) return;
        e.Handled=true;
        Menu.IsOpen=false;
        Toggle.Focus();
    }
}
