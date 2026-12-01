using System.ComponentModel;
using System.Data;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Belcotax.Core;

namespace Belcotax.Studio;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => UseDarkTitleBar();
        // Le modèle est donné juste avant l'affichage : on remet la taille et la position avant que la fenêtre n'apparaisse
        DataContextChanged += (_, _) => RestoreWindowBounds();
    }

    /// <summary>Remet la fenêtre à la taille et à la position de la dernière fermeture (si elle est toujours sur un écran).</summary>
    private void RestoreWindowBounds()
    {
        if (DataContext is not MainViewModel { SavedWindow: { } b } || b.Width < MinWidth / 2 || b.Height < MinHeight / 2) return;
        // Écran débranché depuis : on ne restaure que si au moins un coin de la barre de titre reste visible
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var titleBar = new Rect(b.Left + 20, b.Top, Math.Max(1, b.Width - 40), 30);
        if (!screen.IntersectsWith(titleBar)) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = b.Left;
        Top = b.Top;
        Width = Math.Max(MinWidth, b.Width);
        Height = Math.Max(MinHeight, b.Height);
        if (b.Maximized) WindowState = WindowState.Maximized;
    }

    private void SaveWindowBounds()
    {
        if (DataContext is not MainViewModel vm) return;
        // RestoreBounds : taille « normale » même si la fenêtre est agrandie ou réduite
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) return;
        vm.SaveWindow(new WindowBounds(r.Left, r.Top, r.Width, r.Height, WindowState == WindowState.Maximized));
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (DataContext is MainViewModel { IsBusy: true } busy)
        {
            // Traitement en cours : on l'annule, on attend qu'il s'arrête proprement (pas de fichier à moitié écrit), puis on ferme
            e.Cancel = true;
            base.OnClosing(e);
            busy.CancelCommand.Execute(null);
            await busy.WhenIdle();
            Close();
            return;
        }
        SaveWindowBounds();
        if (DataContext is MainViewModel vm && !vm.ConfirmClose()) e.Cancel = true;
        base.OnClosing(e);
    }

    /// <summary>Aperçu des sources : affiche le vrai nom de colonne (Caption) au lieu du nom technique C0, C1…</summary>
    private void OnAutoGeneratingColumn(object? sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        var table = (sender as DataGrid)?.ItemsSource switch { DataTable t => t, DataView v => v.Table, _ => null };
        if (table?.Columns[e.PropertyName] is DataColumn col) e.Column.Header = col.Caption;
        e.Column.MaxWidth = 320;
    }

    // ---------- Liste déroulante filtrable (style FilterComboBox) ----------

    private void OnFilterComboOpened(object? sender, EventArgs e)
    {
        if (sender is not ComboBox combo || combo.Template.FindName("FilterBox", combo) is not TextBox box) return;
        box.PreviewKeyDown -= OnFilterBoxKeyDown;
        box.PreviewKeyDown += OnFilterBoxKeyDown;
        // Après l'ouverture du popup : le curseur va directement dans la zone de recherche
        Dispatcher.InvokeAsync(() => { box.Focus(); Keyboard.Focus(box); box.SelectAll(); }, DispatcherPriority.Input);
    }

    private void OnFilterComboClosed(object? sender, EventArgs e)
    {
        // Fermeture : on vide le filtre (la liste complète revient, la sélection est conservée)
        if (sender is ComboBox combo) combo.SetCurrentValue(TagProperty, "");
    }

    private void OnFilterBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.TemplatedParent is not ComboBox combo) return;
        switch (e.Key)
        {
            case Key.Enter:
                // Entrée : premier format de la liste filtrée
                if (combo.Items.Count > 0) combo.SelectedItem = combo.Items[0];
                combo.IsDropDownOpen = false;
                e.Handled = true;
                break;
            case Key.Down:
                // ↓ : descendre dans la liste
                if (combo.ItemContainerGenerator.ContainerFromIndex(0) is ComboBoxItem first) first.Focus();
                e.Handled = true;
                break;
            case Key.Escape:
                combo.IsDropDownOpen = false;
                e.Handled = true;
                break;
        }
    }

    // Barre de titre sombre (Windows 10 20H1+ / Windows 11)
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void UseDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var on = 1;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int)); // anciennes versions de Windows 10
        }
        catch (DllNotFoundException) { /* Windows sans DWM : barre claire */ }
        catch (EntryPointNotFoundException) { }
    }
}
