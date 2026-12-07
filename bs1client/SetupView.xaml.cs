using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Bs1.AP.Client;

public partial class SetupView : UserControl
{
    Prefs? _prefs;
    Action<Phrase>? _status;
    bool _busy;

    public SetupView()
    {
        InitializeComponent();
        Lang.Skip(GameLine);
        Lang.Skip(DllLine);
        Lang.Skip(PackLine);
        Lang.Skip(WorldLine);
        Lang.Skip(InstallModButton);
        Lang.Skip(RemoveModButton);
    }

    internal void Bind(Action<Phrase> status) => _status = status;

    internal void Refresh(Prefs prefs)
    {
        _prefs = prefs;
        var exe = GamePaths.Exe();
        GameLine.Text = exe == null
            ? Lang.T("Jeu introuvable. Définis BS1_PATH.")
            : exe;

        var bundled = ModInstaller.BundledPath();
        var installed = ModInstaller.IsInstalled();
        var upToDate = ModInstaller.IsUpToDate();
        var pending = PendingPatch();
        if (exe == null)
            DllLine.Text = Lang.T("DLL absente : le jeu n'est pas trouvé.");
        else if (bundled == null)
            DllLine.Text = Lang.T("dinput8.dll absente à côté du client.");
        else if (!installed)
            DllLine.Text = Lang.T("Pas encore installé. Clique « Mettre à jour le mod » pour l'écrire dans le jeu.");
        else if (pending != null)
            DllLine.Text = Lang.TF("Patch client dispo : {0}. Clique « Mettre à jour le mod » pour l'appliquer.", pending.Name);
        else if (upToDate)
            DllLine.Text = Lang.TF("Installé et à jour : {0}", ModInstaller.InstalledPath()!);
        else
            DllLine.Text = Lang.T("Installé, mais différent de la version du client : clique « Mettre à jour le mod ».");

        var pack = ModInstaller.ModPackDir();
        if (pack == null)
            PackLine.Text = Lang.T("Pack Mods\\Bs1AP : jeu introuvable.");
        else if (!Directory.Exists(pack))
            PackLine.Text = Lang.T("Pack Mods\\Bs1AP absent — Mettre à jour le mod le crée.");
        else if (File.Exists(Path.Combine(pack, "Bs1.AP.Client.exe")))
            PackLine.Text = Lang.TF("Présent : {0}", pack);
        else
            PackLine.Text = Lang.TF("Dossier présent mais client manquant : {0}", pack);

        var need = !upToDate || pending != null || !installed;
        InstallModButton.Content = Lang.T(need ? "Mettre à jour le mod" : "Réinstaller le mod");
        InstallModButton.IsEnabled = !_busy && exe != null && bundled != null;
        RemoveModButton.IsEnabled = !_busy && (installed || (pack != null && Directory.Exists(pack)));

        var apworld = ArchipelagoHost.BundledApworld();
        WorldLine.Text = File.Exists(apworld)
            ? Lang.TF("Livré avec le client : {0}", apworld)
            : Lang.T("bioshock.apworld absent à côté du client.");
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        var exe = GamePaths.Exe();
        if (exe == null)
            return;
        Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + exe + "\"") { UseShellExecute = true });
    }

    async void InstallMod_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _prefs == null)
            return;
        _busy = true;
        InstallModButton.IsEnabled = false;
        RemoveModButton.IsEnabled = false;
        try
        {
            var pending = PendingPatch();
            if (pending != null)
            {
                _status?.Invoke(Phrase.Of("Application du patch {0}…", pending.Name));
                var summary = await PatchUpdater.ApplyAsync(pending, true, _prefs.ArchipelagoPath);
                _status?.Invoke(Phrase.Of(summary));
                if (PatchUpdater.LauncherReplaced)
                {
                    PatchUpdater.Restart();
                    return;
                }
            }

            var msg = ModInstaller.Install();
            _status?.Invoke(Phrase.Of(msg));
        }
        catch (Exception ex)
        {
            _status?.Invoke(Phrase.Of("Mise à jour impossible : {0}", ex.Message));
        }
        finally
        {
            _busy = false;
            Refresh(_prefs!);
        }
    }

    void RemoveMod_Click(object sender, RoutedEventArgs e)
    {
        var msg = ModInstaller.Uninstall();
        _status?.Invoke(Phrase.Of(msg));
        if (_prefs != null)
            Refresh(_prefs);
    }

    /* Local only — jamais de HTTP sync ici (sinon le client freeze au démarrage). */
    static PatchInfo? PendingPatch()
    {
        try
        {
            return PatchUpdater.FindManual();
        }
        catch (Exception)
        {
            return null;
        }
    }
}

