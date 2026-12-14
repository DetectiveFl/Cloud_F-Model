using System.Windows;
using FModel.ViewModels;

namespace FModel.Views;

public partial class BackupManager
{
    private readonly BackupManagerViewModel _viewModel;

    public BackupManager(string gameName)
    {
        DataContext = _viewModel = new BackupManagerViewModel(gameName);
        InitializeComponent();
    }

    private async void OnCompare(object sender, RoutedEventArgs e)
    {
        var pick = new Microsoft.Win32.OpenFileDialog { Filter = "FModel backup|*.fbkp", InitialDirectory = Settings.UserSettings.Default.BackupsDirectory, Title = "Older snapshot" };
        if (pick.ShowDialog(this) != true) return;
        var before = pick.FileName;
        pick.Title = "Newer snapshot";
        if (pick.ShowDialog(this) != true) return;
        var after = pick.FileName;
        var save = new Microsoft.Win32.SaveFileDialog { Filter = "Tab separated report|*.tsv", FileName = "FModel-diff.tsv" };
        if (save.ShowDialog(this) != true) return;
        var output = save.FileName;
        try
        {
            var summary = await System.Threading.Tasks.Task.Run(() => BackupDiff.Compare(before, after, output));
            MessageBox.Show(summary, "FModel");
        }
        catch (System.Exception ex) { MessageBox.Show(ex.Message, "FModel"); }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.Initialize();
    }

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        await _viewModel.Download();
    }

    private async void OnCreateBackupClick(object sender, RoutedEventArgs e)
    {
        await _viewModel.CreateBackup();
    }
}