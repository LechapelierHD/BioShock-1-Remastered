using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Bs1.AP.Client;

public partial class HostView : UserControl
{
    static readonly string[] Titles =
    [
        "Installer Archipelago 0.6.2",
        "Installer l'apworld",
        "Rassembler les YAML",
        "Générer le multimonde",
        "Ouvrir la room",
        "C'est parti",
    ];

    Prefs? _prefs;
    Action<string>? _log;
    Action<Phrase>? _status;
    Action? _play;
    bool _loading;
    bool _busy;

    public HostView()
    {
        InitializeComponent();
        Lang.Skip(StepCounter);
        Lang.Skip(StepTitle);
        Lang.Skip(ApStatus);
        Lang.Skip(WorldStatus);
        Lang.Skip(YamlStatus);
        Lang.Skip(GenerateStatus);
        Lang.Skip(StepNumber);
    }

    internal void Bind(Prefs prefs, Action<string> log, Action<Phrase> status, Action play)
    {
        _prefs = prefs;
        _log = log;
        _status = status;
        _play = play;
        if (string.IsNullOrWhiteSpace(prefs.ArchipelagoPath))
        {
            var found = ArchipelagoHost.Find();
            if (found != null)
                prefs.ArchipelagoPath = found;
        }
    }

    internal void Open()
    {
        if (_prefs == null)
            return;
        _loading = true;
        ApPathBox.Text = _prefs.ArchipelagoPath;
        _loading = false;
        Show(Math.Clamp(_prefs.HostStep, 0, Titles.Length - 1));
    }

    internal void Relabel()
    {
        if (_prefs != null && IsVisible)
            Show(_prefs.HostStep);
    }

    void Show(int index)
    {
        if (_prefs == null)
            return;
        index = Math.Clamp(index, 0, Titles.Length - 1);
        _prefs.HostStep = index;
        _prefs.Save();
        StepCounter.Text = Lang.TF("Étape {0} sur {1}", index + 1, Titles.Length);
        StepNumber.Text = (index + 1).ToString();
        StepTitle.Text = Lang.T(Titles[index]);
        UIElement[] panels = [PanelAp, PanelWorld, PanelYaml, PanelGenerate, PanelHost, PanelDone];
        for (var i = 0; i < panels.Length; i++)
            panels[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        Paint();
    }

    void Paint()
    {
        if (_prefs == null)
            return;
        var path = _prefs.ArchipelagoPath;
        if (ArchipelagoHost.IsInstall(path))
            ApStatus.Text = Lang.TF("Archipelago trouvé : {0}", path);
        else
            ApStatus.Text = Lang.T("ArchipelagoGenerate.exe ou Generate.py est introuvable dans ce dossier.");

        if (!ArchipelagoHost.IsInstall(path))
            WorldStatus.Text = Lang.T("Indique d'abord le dossier d'Archipelago.");
        else if (ArchipelagoHost.ApworldReady(path))
            WorldStatus.Text = Lang.T("apworld BioShock installé et identique à celui du client.");
        else if (File.Exists(ArchipelagoHost.InstalledApworld(path)))
            WorldStatus.Text = Lang.T("Une autre copie de l'apworld est installée. Remplace-la.");
        else
            WorldStatus.Text = Lang.T("apworld pas encore installé.");

        YamlList.Items.Clear();
        var mine = 0;
        foreach (var yaml in _prefs.HostYamls.Where(File.Exists))
        {
            var game = ReadGame(yaml);
            if (game == YamlFile.Game)
                mine++;
            YamlList.Items.Add(new ListBoxItem { Content = Path.GetFileName(yaml) + "  —  " + game, Tag = yaml });
        }
        YamlStatus.Text = Lang.TF("{0} YAML, dont {1} pour BioShock.", YamlList.Items.Count, mine);
        GenerateStatus.Text = File.Exists(_prefs.LastGeneratedZip)
            ? _prefs.LastGeneratedZip
            : Lang.T("Aucune partie générée pour l'instant.");
        StepDone.Visibility = _prefs.HostStep < Titles.Length - 1 && Ready(_prefs.HostStep)
            ? Visibility.Visible
            : Visibility.Collapsed;
        var window = Window.GetWindow(this) as MainWindow;
        if (window == null || Visibility != Visibility.Visible)
            return;
        var index = _prefs.HostStep;
        var ready = Ready(index);
        if (index < Titles.Length - 1)
        {
            window.SetFooter(
                new FooterButton("Retour", false, () => { if (index > 0) Show(index - 1); }, index > 0),
                new FooterButton("Suivant", true, () => { if (Ready(_prefs.HostStep)) Show(_prefs.HostStep + 1); }, ready));
        }
        else
        {
            window.SetFooter(
                new FooterButton("Retour", false, () => Show(index - 1), true),
                new FooterButton("Aller à la partie", true, () => _play?.Invoke(), true));
        }
    }

    bool Ready(int index)
    {
        if (_prefs == null)
            return false;
        return index switch
        {
            0 => ArchipelagoHost.IsInstall(_prefs.ArchipelagoPath),
            1 => ArchipelagoHost.ApworldReady(_prefs.ArchipelagoPath),
            2 => _prefs.HostYamls.Any(File.Exists),
            3 => File.Exists(_prefs.LastGeneratedZip),
            _ => true,
        };
    }

    void ApPath_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading || _prefs == null)
            return;
        _prefs.ArchipelagoPath = ApPathBox.Text.Trim();
        _prefs.Save();
        Paint();
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = Lang.T("Dossier d'Archipelago") };
        if (dlg.ShowDialog() == true)
            ApPathBox.Text = dlg.FolderName;
    }

    void GetAp_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo(ArchipelagoHost.ReleasesUrl) { UseShellExecute = true });
    }

    void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_prefs == null || !ArchipelagoHost.IsInstall(_prefs.ArchipelagoPath))
        {
            _status?.Invoke(Phrase.Of("Indique d'abord le dossier d'Archipelago."));
            return;
        }
        try
        {
            ArchipelagoHost.InstallApworld(_prefs.ArchipelagoPath);
            _status?.Invoke(Phrase.Of("apworld BioShock installé."));
        }
        catch (Exception ex)
        {
            _status?.Invoke(Phrase.Of("Impossible d'installer l'apworld : {0}", ex.Message));
        }
        Paint();
    }

    void OpenWorlds_Click(object sender, RoutedEventArgs e)
    {
        if (_prefs == null)
            return;
        var dir = Path.Combine(_prefs.ArchipelagoPath, "custom_worlds");
        if (Directory.Exists(dir))
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_prefs == null)
            return;
        var dlg = new OpenFileDialog
        {
            Filter = "YAML Archipelago (*.yaml;*.yml)|*.yaml;*.yml",
            Multiselect = true,
        };
        if (dlg.ShowDialog() != true)
            return;
        foreach (var file in dlg.FileNames)
            _prefs.AddYaml(file);
        _prefs.Save();
        Paint();
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_prefs == null || YamlList.SelectedItem is not ListBoxItem item || item.Tag is not string path)
            return;
        _prefs.HostYamls.RemoveAll(itemPath => string.Equals(itemPath, path, StringComparison.OrdinalIgnoreCase));
        _prefs.Save();
        Paint();
    }

    async void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _prefs == null)
            return;
        var yamls = _prefs.HostYamls.Where(File.Exists).ToList();
        if (yamls.Count == 0 || !ArchipelagoHost.IsInstall(_prefs.ArchipelagoPath))
            return;
        _busy = true;
        GenerateButton.IsEnabled = false;
        try
        {
            var zip = await ArchipelagoHost.GenerateAsync(_prefs.ArchipelagoPath, yamls, line => _log?.Invoke(line));
            _prefs.LastGeneratedZip = zip;
            _prefs.Save();
            _status?.Invoke(Phrase.Of("Multimonde généré : {0}", Path.GetFileName(zip)));
        }
        catch (Exception ex)
        {
            _log?.Invoke(ex.Message);
            _status?.Invoke(Phrase.Of("La génération a échoué : {0}", ex.Message));
        }
        finally
        {
            _busy = false;
            GenerateButton.IsEnabled = true;
            Paint();
        }
    }

    void Upload_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo(ArchipelagoHost.UploadUrl) { UseShellExecute = true });
    }

    void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (_prefs != null && File.Exists(_prefs.LastGeneratedZip))
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + _prefs.LastGeneratedZip + "\"") { UseShellExecute = true });
    }

    void Server_Click(object sender, RoutedEventArgs e)
    {
        if (_prefs == null || !File.Exists(_prefs.LastGeneratedZip))
        {
            _status?.Invoke(Phrase.Of("Génère d'abord le multimonde."));
            return;
        }
        try
        {
            ArchipelagoHost.StartServer(_prefs.ArchipelagoPath, _prefs.LastGeneratedZip);
            _status?.Invoke(Phrase.Of("Serveur local lancé. Adresse : localhost"));
        }
        catch (Exception ex)
        {
            _status?.Invoke(Phrase.Of("Impossible de lancer le serveur : {0}", ex.Message));
        }
    }

    static string ReadGame(string path)
    {
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (!line.StartsWith("game:", StringComparison.Ordinal))
                continue;
            return line["game:".Length..].Trim().Trim('"');
        }
        return "";
    }
}
