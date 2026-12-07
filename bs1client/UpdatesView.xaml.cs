using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace Bs1.AP.Client;

public partial class UpdatesView : UserControl
{
    public event Action? Cleared;

    public UpdatesView()
    {
        InitializeComponent();
        Lang.Skip(InstalledText);
        Lang.Skip(SourceText);
        Lang.Skip(ManualText);
        Lang.Skip(EmptyText);
        Lang.Skip(ClearButton);
    }

    internal void ShowFeed(PatchFeed? feed)
    {
        InstalledText.Text = Lang.TF("Version installée : {0}", PatchUpdater.CurrentLabel);
        SourceText.Text = feed?.Source.Length > 0
            ? Lang.TF("Source : {0}", feed.Source)
            : PatchUpdater.ManualFolder;
        var old = PatchUpdater.CountOld();
        ManualText.Text = old == 0
            ? PatchUpdater.ManualFolder
            : Lang.TF("{0}  ·  {1} vieux patch(s) (installés + cache AppData)", PatchUpdater.ManualFolder, old);
        ClearButton.Content = old == 0
            ? Lang.T("Vider les vieux patchs")
            : Lang.TF("Vider les vieux patchs ({0})", old);
        PatchList.Children.Clear();
        var latest = feed?.Latest;
        if (feed?.Error != null)
        {
            EmptyText.Text = feed.Error;
            EmptyText.Visibility = Visibility.Visible;
            return;
        }
        if (latest == null)
        {
            EmptyText.Text = Lang.T("Aucune mise à jour listée.");
            EmptyText.Visibility = Visibility.Visible;
            return;
        }
        EmptyText.Visibility = Visibility.Collapsed;
        var card = new StackPanel();
        card.Children.Add(new TextBlock
        {
            Text = latest.Name + "  ·  " + latest.LocalTitle,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        if (latest.Date.Length > 0)
        {
            card.Children.Add(new TextBlock
            {
                Text = latest.Date,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = (System.Windows.Media.Brush)FindResource("SubtleTextBrush"),
            });
        }
        foreach (var note in latest.LocalNotes)
        {
            card.Children.Add(new TextBlock
            {
                Text = "• " + note,
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            });
        }
        PatchList.Children.Add(new Border
        {
            Style = (Style)FindResource("CardStyle"),
            Child = card,
        });
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", PatchUpdater.ManualFolder) { UseShellExecute = true });
    }

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        var count = PatchUpdater.CountOld();
        if (count == 0)
            return;
        var answer = MessageBox.Show(
            Lang.TF("Supprimer {0} zip déjà appliqué(s) ?\n\nLe client et le mod en jeu restent inchangés.", count),
            "BioShock Archipelago",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK)
            return;
        PatchUpdater.ClearOld();
        Cleared?.Invoke();
    }
}
