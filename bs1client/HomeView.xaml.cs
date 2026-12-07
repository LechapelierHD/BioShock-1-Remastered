using System.Windows;
using System.Windows.Controls;

namespace Bs1.AP.Client;

public partial class HomeView : UserControl
{
    Prefs? _prefs;

    public event Action? JoinRequested;
    public event Action? HostRequested;
    public event Action? LaunchRequested;
    public event Action? ResumeRequested;
    public event Action? DoneRequested;

    public HomeView()
    {
        InitializeComponent();
        Lang.Skip(WarpStatus);
        Lang.Skip(BannerTitle);
        Lang.Skip(BannerBody);
        Lang.Skip(ModHintText);
    }

    internal Session? Link { get; set; }

    static readonly (string Map, string Title)[] Destinations =
    [
        ("1-Medical", "Medical Pavilion"), ("2-Fisheries", "Neptune's Bounty"), ("3-Arcadia", "Arcadia"),
        ("4-Recreation", "Fort Frolic"), ("5-Hephaestus", "Hephaestus"), ("6-Slums", "Apollo Square"),
        ("7-Science", "Point Prometheus"), ("2-SubBay", "Smuggler's Hideout"), ("3-Market", "Farmer's Market"),
        ("6-Resi", "Olympus Heights"),
    ];

    void Warp_Open(object? sender, EventArgs e)
    {
        var visited = Link?.VisitedMaps() ?? [];
        WarpBox.ItemsSource = Destinations.Where(d => visited.Contains(d.Map) && Link?.Locked(d.Map) != true)
            .Select(d => new KeyValuePair<string, string>(d.Map, d.Title)).ToList();
        WarpStatus.Text = WarpBox.Items.Count > 0 ? ""
            : Lang.T("Connecte-toi et visite un niveau pour pouvoir y revenir.");
    }

    async void Warp_Click(object sender, RoutedEventArgs e)
    {
        if (WarpBox.SelectedValue is not string map)
            return;
        var reply = await Task.Run(() => GamePipe.Warp(map));
        WarpStatus.Text = reply.Ok
            ? Lang.T("Reviens dans le jeu : la téléportation part tout de suite. Sauvegarde avant.")
            : Lang.T("Téléportation impossible : lance le jeu avec le mod à jour.");
    }

    internal void Refresh(Prefs prefs)
    {
        _prefs = prefs;
        var session = prefs.Session;
        var active = session != null
            && !string.IsNullOrWhiteSpace(session.Server)
            && !string.IsNullOrWhiteSpace(session.Slot);
        SessionBanner.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        Hint.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        StartButtons.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        var needMod = GamePaths.Exe() != null && !ModInstaller.IsUpToDate();
        ModHint.Visibility = needMod ? Visibility.Visible : Visibility.Collapsed;
        ModHintText.Text = needMod
            ? Lang.T("Le mod n'est pas à jour dans le jeu. Va dans État de la configuration et clique « Mettre à jour le mod ».")
            : "";
        if (!active || session == null)
            return;

        BannerTitle.Text = Lang.TF("Ton multimonde {0} est prêt !", session.Slot);
        var seed = session.Seed.Length > 0 ? Lang.TF(" (seed {0})", session.Seed) : "";
        var progress = session.TotalChecks > 0
            ? Lang.TF(" Progression : {0} / {1} checks.", session.DoneChecks, session.TotalChecks)
            : "";
        BannerBody.Text = Lang.TF(
            "Connecté à {0}{1}.{2} Lance BioShock Remastered, puis « Rejoindre la partie » pour rouvrir la room. « J'ai fini avec ce multimonde » oublie la seed.",
            session.Server, seed, progress);
    }

    void Join_Click(object sender, RoutedEventArgs e) => JoinRequested?.Invoke();
    void Host_Click(object sender, RoutedEventArgs e) => HostRequested?.Invoke();
    void Launch_Click(object sender, RoutedEventArgs e) => LaunchRequested?.Invoke();
    void Resume_Click(object sender, RoutedEventArgs e) => ResumeRequested?.Invoke();

    void Done_Click(object sender, RoutedEventArgs e)
    {
        /* Jeu ouvert : il garde la seed en mémoire et réécrirait les sauvegardes. */
        if (System.Diagnostics.Process.GetProcessesByName("BioshockHD").Length > 0)
        {
            MessageBox.Show(Lang.T("Ferme BioShock avant de terminer ce multimonde."), "BioShock Remastered Archipelago",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show(
                Lang.T("Terminer ce multimonde ? Les sauvegardes faites pendant cette seed seront retirées du jeu (rangées dans le dossier bs1ap\archive). Le mod reste installé."),
                "BioShock Remastered Archipelago",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        DoneRequested?.Invoke();
    }
}
