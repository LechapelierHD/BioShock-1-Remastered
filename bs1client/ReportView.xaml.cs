using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Bs1.AP.Client;

public partial class ReportView : UserControl
{
    readonly List<string> _files = [];
    Func<BugReport.Snapshot>? _snapshot;
    Action<Phrase>? _status;
    string _attachNote = "";

    public ReportView()
    {
        InitializeComponent();
        if (!ReportSender.Configured)
        {
            SendBox.Visibility = Visibility.Collapsed;
            SendHint.Visibility = Visibility.Collapsed;
        }
        Lang.Skip(AttachText);
        Lang.Skip(ResultText);
        Lang.Skip(EmptyText);
    }

    internal void Bind(Func<BugReport.Snapshot> snapshot, Action<Phrase> status, IEnumerable<string> levels)
    {
        _snapshot = snapshot;
        _status = status;
        LevelBox.Items.Add(new ComboBoxItem { Content = "Je ne sais pas" });
        foreach (var level in levels)
            LevelBox.Items.Add(new ComboBoxItem { Content = level });
        LevelBox.SelectedIndex = 0;
    }

    internal void Refresh()
    {
        ShowFiles();
        HistoryList.Children.Clear();
        var list = ReportStore.Load();
        EmptyText.Text = list.Count == 0 ? Lang.T("Aucun rapport pour l'instant.") : "";
        foreach (var entry in list.Take(20))
            HistoryList.Children.Add(Row(entry));
    }

    UIElement Row(ReportEntry entry)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = entry.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock
        {
            Text = entry.Date.ToString("g") + "  ·  " + Lang.T(entry.Category) + "  ·  " + entry.Id
                + (entry.Sent ? "  ·  " + Lang.T("envoyé") : ""),
            Margin = new Thickness(0, 4, 0, 8),
            Foreground = (System.Windows.Media.Brush)FindResource("SubtleTextBrush"),
        });
        var buttons = new WrapPanel();
        if (!entry.Sent && ReportSender.Configured)
            buttons.Children.Add(Small("Envoyer", () => _ = Deliver(entry)));
        buttons.Children.Add(Small("Montrer le zip", () => Reveal(ReportStore.PathOf(entry))));
        buttons.Children.Add(Small("Copier le résumé", () =>
        {
            Clipboard.SetText(entry.Summary);
            _status?.Invoke(Phrase.Of("Résumé copié."));
        }));
        buttons.Children.Add(Small("Supprimer", () =>
        {
            if (MessageBox.Show(Lang.TF("Supprimer définitivement le rapport « {0} » ?", entry.Title), "BioShock Remastered",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            ReportStore.Delete(entry);
            Refresh();
        }));
        panel.Children.Add(buttons);
        return new Border { Style = (Style)FindResource("CardStyle"), Child = panel };
    }

    Button Small(string french, Action click)
    {
        var button = new Button { Content = Lang.T(french), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
        Lang.Skip(button);
        button.Click += (_, _) =>
        {
            try { click(); }
            catch (Exception ex) { _status?.Invoke(Phrase.Of("Impossible : {0}", ex.Message)); }
        };
        return button;
    }

    static void Reveal(string path)
        => Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });

    const string TicketUrl = "https://discord.com/channels/1565809199609421956/1567939407443402904/1567939408122875996";

    void Ticket_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(TicketUrl) { UseShellExecute = true }); }
        catch (Exception ex) { _status?.Invoke(Phrase.Of("Impossible : {0}", ex.Message)); }
    }

    void Attach_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = "Images, logs|*.png;*.jpg;*.jpeg;*.bmp;*.txt;*.log;*.yaml|*.*|*.*" };
        if (dialog.ShowDialog() != true)
            return;
        _attachNote = "";
        foreach (var file in dialog.FileNames)
        {
            if (new FileInfo(file).Length > ReportStore.MaxAttachment)
                _attachNote = Lang.TF("Ignoré (plus de 20 Mo) : {0}", Path.GetFileName(file));
            else if (!_files.Contains(file))
                _files.Add(file);
        }
        ShowFiles();
    }

    void Detach_Click(object sender, RoutedEventArgs e)
    {
        _files.Clear();
        _attachNote = "";
        ShowFiles();
    }

    void ShowFiles()
    {
        var names = _files.Count == 0 ? Lang.T("Aucun fichier joint.") : string.Join(", ", _files.Select(Path.GetFileName));
        AttachText.Text = _attachNote.Length == 0 ? names : names + "\n" + _attachNote;
    }

    static string French(ComboBox box)
    {
        /* La liste peut être affichée en anglais : le rapport garde l'index, le texte reste en français. */
        string[] categories = ["Objet non reçu", "Check non envoyé", "Crash ou freeze du jeu", "Connexion à la room", "Problème du client", "Génération / YAML", "Autre"];
        string[] frequencies = ["Une fois", "Parfois", "À chaque fois"];
        var list = box.Name == "CategoryBox" ? categories : frequencies;
        return list[Math.Clamp(box.SelectedIndex, 0, list.Length - 1)];
    }

    readonly HashSet<string> _sending = [];

    async Task Deliver(ReportEntry entry)
    {
        if (!_sending.Add(entry.Id))
            return;
        try
        {
            ResultText.Text = Lang.TF("Envoi du rapport {0}…", entry.Id);
            var error = await ReportSender.Send(entry);
            if (error == null)
            {
                ReportStore.MarkSent(entry);
                Refresh();
                ResultText.Text = Lang.TF("Rapport {0} envoyé au développeur. Merci !", entry.Id);
            }
            else
                ResultText.Text = Lang.TF("Envoi impossible ({0}). Le rapport est gardé : réessaie avec « Envoyer ».", Lang.T(error));
        }
        catch (Exception ex)
        {
            ReportStore.LogCrash(ex);
            ResultText.Text = Lang.TF("Impossible : {0}", ex.Message);
        }
        finally
        {
            _sending.Remove(entry.Id);
        }
    }

    async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot == null)
            return;
        var title = TitleBox.Text.Trim();
        var description = DescriptionBox.Text.Trim();
        if (title.Length == 0 || description.Length == 0)
        {
            ResultText.Text = Lang.T("Remplis le titre et la description.");
            return;
        }
        var level = LevelBox.SelectedIndex <= 0 ? "?" : (LevelBox.SelectedItem as ComboBoxItem)?.Content as string ?? "?";
        var report = new UserReport(title, French(CategoryBox), French(FrequencyBox), level, description,
            StepsBox.Text.Trim(), _files.ToList());
        CreateButton.IsEnabled = false;
        ResultText.Text = Lang.T("Création du rapport…");
        try
        {
            var shot = _snapshot();
            var entry = await Task.Run(() => BugReport.Create(shot, report));
            ReportStore.Add(entry);
            TitleBox.Clear();
            DescriptionBox.Clear();
            StepsBox.Clear();
            _files.Clear();
            _attachNote = "";
            Refresh();
            ResultText.Text = Lang.TF("Rapport {0} créé. Fais un ticket sur le Discord et glisses-y le zip.", entry.Id);
            if (ReportSender.Configured && SendBox.IsChecked == true)
                await Deliver(entry);
            else
                Reveal(ReportStore.PathOf(entry));
        }
        catch (Exception ex)
        {
            ReportStore.LogCrash(ex);
            ResultText.Text = Lang.TF("Impossible de créer le rapport : {0}", ex.Message);
        }
        finally
        {
            CreateButton.IsEnabled = true;
        }
    }
}
