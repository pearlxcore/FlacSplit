using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace FlacSplit;

public partial class MainWindow : Window
{
    Album? album;
    readonly HashSet<int> selected = new();
    CancellationTokenSource? cancellation;
    public MainWindow()
    {
        InitializeComponent();
        EncodingChoice.ItemsSource=OutputFormat.Choices;
        EncodingChoice.SelectedItem=OutputFormat.Flac;
        var args=Environment.GetCommandLineArgs();
        if(args.Length==2) Loaded+=async (_,_)=>await LoadAlbum(args[1]);
    }
    async void Open(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Filter="Album images and cue sheets|*.flac;*.cue"};
        if(dialog.ShowDialog(this)==true) await LoadAlbum(dialog.FileName);
    }
    async Task LoadAlbum(string path)
    {
        OpenButton.IsEnabled=Split.IsEnabled=false;
        try
        {
            album=await Album.Load(path);
            selected.Clear();
            selected.UnionWith(album.Songs.Select(song => song.Number));
            Heading.Text=$"{album.Artist}   ·   {album.Title}";
            Destination.Text=Path.Combine(Path.GetDirectoryName(album.Audio)!,FolderName());
            Bar.Value=0;
            Status.Text=$"{album.Songs.Count} tracks   ·   {album.Rate:N0} Hz";
            Refresh();
        }
        catch(Exception ex) { album=null; Preview.ItemsSource=null; Heading.Text="Choose an album image"; Destination.Clear(); Status.Text=ex.Message; }
        finally { OpenButton.IsEnabled=true; UpdateSelection(); }
    }
    OutputFormat SelectedFormat => (OutputFormat)EncodingChoice.SelectedItem;
    void EncodingChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (EncodingChoice.SelectedItem is not OutputFormat format) return;
        BitrateOptions.Visibility = format.Bitrate == null ? Visibility.Collapsed : Visibility.Visible;
        BitrateChoice.ItemsSource = format.Bitrate == null ? null : new[] { 96, 128, 160, 192, 224, 256, 320 };
        if (format.Bitrate != null)
            BitrateChoice.SelectedItem = int.Parse(format.Bitrate.TrimEnd('k'));
        if (album != null) Refresh();
    }
    OutputFormat ExportFormat => BitrateChoice.SelectedItem is int rate && SelectedFormat.Bitrate != null
        ? SelectedFormat with { Bitrate = $"{rate}k" }
        : SelectedFormat;
    string FolderName()=>Album.Safe(album!.Title)+" - Tracks";
    void Refresh()=>Preview.ItemsSource=album?.Songs.Select(t=>new { Included=selected.Contains(t.Number),t.Number,t.Title,Duration=TimeSpan.FromSeconds((t.End-t.Start)/(double)album.Rate).ToString(@"m\:ss"),File=t.Name(Format.SelectedIndex==1,SelectedFormat) }).ToList();
    void UpdateSelection()
    {
        SelectionTools.IsEnabled = album != null && cancellation == null;
        Split.IsEnabled = SelectionTools.IsEnabled && selected.Count > 0;
        SelectedCount.Text = album == null ? "" : $"{selected.Count} of {album.Songs.Count} selected";
    }
    void SelectAll(object sender, RoutedEventArgs e)
    {
        if (album == null) return;
        selected.UnionWith(album.Songs.Select(song => song.Number));
        Refresh();
        UpdateSelection();
    }
    void ClearSelection(object sender, RoutedEventArgs e)
    {
        selected.Clear();
        Refresh();
        UpdateSelection();
    }
    void ToggleTrack(object sender, RoutedEventArgs e)
    {
        var box = (System.Windows.Controls.CheckBox)sender;
        int number = (int)box.Tag;
        if (box.IsChecked == true) selected.Add(number);
        else selected.Remove(number);
        Refresh();
        UpdateSelection();
    }
    void FormatChanged(object sender,RoutedEventArgs e) { if(album!=null) Refresh(); }
    void Browse(object sender,RoutedEventArgs e)
    {
        if(album==null) return;
        var dialog=new OpenFolderDialog();
        if(dialog.ShowDialog(this)==true) Destination.Text=Path.Combine(dialog.FolderName,FolderName());
    }
    async void Extract(object sender,RoutedEventArgs e)
    {
        if(album==null) return;
        cancellation=new();
        Preview.IsEnabled=SelectionTools.IsEnabled=Options.IsEnabled=OpenButton.IsEnabled=Split.IsEnabled=false;
        Stop.Visibility=Visibility.Visible;
        Bar.Maximum=selected.Count;
        try
        {
            await album.Extract(Destination.Text,Format.SelectedIndex==1,Cover.IsChecked==true,(i,title)=>{Bar.Value=i; Status.Text=$"Extracting {i+1} of {album.Songs.Count} · {title}";},cancellation.Token,ExportFormat,selected);
            Bar.Value=Bar.Maximum; Status.Text=$"Saved {selected.Count} tracks.";
        }
        catch(OperationCanceledException) { Status.Text="Extraction cancelled."; }
        catch(Exception ex) { Status.Text=ex.Message; }
        finally { cancellation.Dispose(); cancellation=null; Preview.IsEnabled=Options.IsEnabled=OpenButton.IsEnabled=true; UpdateSelection(); Stop.Visibility=Visibility.Collapsed; }
    }
    void Cancel(object sender,RoutedEventArgs e)=>cancellation?.Cancel();
    protected override void OnClosing(CancelEventArgs e)
    {
        if(cancellation!=null) { cancellation.Cancel(); e.Cancel=true; }
        base.OnClosing(e);
    }
}
