using System.Windows;
using System.Windows.Threading;
using Belcotax.Core;
using Microsoft.Win32;

namespace Belcotax.Studio;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        var dialogs = new WpfDialogService();
        var vm = new MainViewModel(dialogs);
        var window = new MainWindow { DataContext = vm };
        dialogs.Owner = window;
        MainWindow = window;
        window.Show();
        // La fenêtre s'affiche d'abord ; schémas et dernier format sont chargés juste après le premier affichage
        vm.Status = "Loading the SPF schemas…";
        window.ContentRendered += StartOnce;
        void StartOnce(object? s, EventArgs _)
        {
            window.ContentRendered -= StartOnce;
            window.Dispatcher.InvokeAsync(vm.Start, System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var text = $"An unexpected error occurred:\n\n{e.Exception.Message}\n\nYour configuration is saved automatically and has not been lost.";
        if (MainWindow is null) MessageBox.Show(text, "Belcotax Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        else MessageBox.Show(MainWindow, text, "Belcotax Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}

/// <summary>Dialogues Windows (fichiers, messages, presse-papiers) fournis à la logique de l'interface.</summary>
public sealed class WpfDialogService : IDialogService
{
    public Window? Owner { get; set; }
    private const string Title = "Belcotax Studio";

    public string? OpenFile(string title, string filter)
    {
        var d = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return (Owner is null ? d.ShowDialog() : d.ShowDialog(Owner)) == true ? d.FileName : null;
    }

    public string? SaveFile(string title, string filter, string defaultName)
    {
        var d = new SaveFileDialog { Title = title, Filter = filter, FileName = defaultName, OverwritePrompt = true };
        return (Owner is null ? d.ShowDialog() : d.ShowDialog(Owner)) == true ? d.FileName : null;
    }

    public void Error(string message) => Show(message, MessageBoxImage.Error);
    public void Info(string message) => Show(message, MessageBoxImage.Information);

    public bool Confirm(string message) =>
        (Owner is null ? MessageBox.Show(message, Title, MessageBoxButton.YesNo, MessageBoxImage.Question)
                       : MessageBox.Show(Owner, message, Title, MessageBoxButton.YesNo, MessageBoxImage.Question)) == MessageBoxResult.Yes;

    public void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Error($"Could not open the folder:\n{path}\n\n{ex.Message}");
        }
    }

    public void CopyToClipboard(string text)
    {
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.COMException) { /* presse-papiers occupé par une autre application */ }
    }

    private void Show(string message, MessageBoxImage icon)
    {
        if (Owner is null) MessageBox.Show(message, Title, MessageBoxButton.OK, icon);
        else MessageBox.Show(Owner, message, Title, MessageBoxButton.OK, icon);
    }
}
