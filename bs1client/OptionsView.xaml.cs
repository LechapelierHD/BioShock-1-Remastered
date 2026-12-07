using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Bs1.AP.Client;

public partial class OptionsView : UserControl
{
    Catalog? _catalog;
    Prefs? _prefs;
    Action<string>? _slotChanged;
    Action<Phrase>? _status;
    Action<string, string, string>? _connect;
    Action? _play;
    int _step = 1;
    bool _loading;
    int _all;

    public OptionsView()
    {
        InitializeComponent();
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "playtest.txt")))
            CorpsePlaytest.Visibility = Visibility.Visible;
        Lang.Skip(TotalText);
        Lang.Skip(Preview);
        Lang.Skip(YamlPathText);
        Lang.Skip(DoneText);
    }

    internal void Attach(Action<string, string, string> connect, Action play)
    {
        _connect = connect;
        _play = play;
    }

    internal void Open()
    {
        if (_prefs == null)
            return;
        RoomServer.Text = _prefs.Server;
        RoomSlot.Text = _prefs.Slot;
        ShowStep(1);
    }

    internal void Bind(Catalog catalog, Prefs prefs, Action<string> slotChanged, Action<Phrase> status)
    {
        _catalog = catalog;
        _prefs = prefs;
        _slotChanged = slotChanged;
        _status = status;
        _all = catalog.Places.Count;
        Load();
    }

    internal void Relabel()
    {
        Paint();
        if (IsVisible)
            ShowStep(_step);
    }

    void ShowStep(int step)
    {
        _step = step;
        Step1.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;
        Step4.Visibility = step == 4 ? Visibility.Visible : Visibility.Collapsed;
        if (Window.GetWindow(this) is not MainWindow window)
            return;
        if (step == 1)
            window.SetFooter(
                new FooterButton("Retour", false, () => window.ShowPage("home")),
                new FooterButton("Continuer", true, FromStep1));
        else if (step == 2)
            window.SetFooter(
                new FooterButton("Retour", false, () => ShowStep(1)),
                new FooterButton("Continuer", true, () => ShowStep(3)));
        else if (step == 3)
            window.SetFooter(
                new FooterButton("Retour", false, () => ShowStep(2)),
                new FooterButton("Rejoindre", true, JoinRoom));
        else
            window.SetFooter(
                new FooterButton("Retour à l'accueil", false, () => window.ShowPage("home")),
                new FooterButton("Aller à la partie", true, () => _play?.Invoke()));
    }

    void FromStep1()
    {
        if (!Store())
            return;
        ShowStep(2);
    }

    void JoinRoom()
    {
        if (_prefs == null)
            return;
        var slot = RoomSlot.Text.Trim();
        if (slot.Length == 0 || char.IsWhiteSpace(slot[0]))
        {
            _status?.Invoke(Phrase.Of("Indique un nom de slot (1 à 16 caractères)."));
            return;
        }
        _prefs.Slot = slot;
        _prefs.Server = RoomServer.Text.Trim();
        SlotBox.Text = slot;
        _prefs.Save();
        _slotChanged?.Invoke(slot);
        _connect?.Invoke(_prefs.Server, slot, RoomPassword.Password);
        ShowStep(4);
    }

    void Load()
    {
        if (_prefs == null)
            return;
        _loading = true;
        SlotBox.Text = _prefs.Slot;
        ScopePicker.SelectedIndex = _prefs.LocationScope switch
        {
            "key" => 0,
            "plus_safes" => 2,
            "plus_containers" => 3,
            "everything" => 4,
            _ => 1,
        };
        KitPicker.SelectedIndex = _prefs.StartingKit switch
        {
            "none" => 0,
            "basic" => 1,
            _ => 2,
        };
        BalancePicker.SelectedIndex = _prefs.Balancing switch
        {
            "disabled" => 0,
            "extreme" => 2,
            _ => 1,
        };
        AccessPicker.SelectedIndex = _prefs.Accessibility == "minimal" ? 1 : 0;
        SistersPicker.SelectedIndex = _prefs.LittleSisters ? 1 : 0;
        ContainerPicker.SelectedIndex = _prefs.ContainerPercentage switch { 25 => 0, 50 => 1, 75 => 2, _ => 3 };
        ShopChecksPicker.SelectedIndex = Math.Clamp(_prefs.ShopChecks, 1, 3) - 1;
        PricePicker.SelectedIndex = (_prefs.ShopPriceMin, _prefs.ShopPriceMax) switch { (0, 0) => 0, (5, 30) => 1, (30, 150) => 3, _ => 2 };
        InflationPicker.SelectedIndex = _prefs.ShopInflation switch { 0 => 0, 30 => 2, 50 => 3, _ => 1 };
        MachProgPicker.SelectedIndex = _prefs.ProgressionInMachines ? 1 : 0;
        CorpsePicker.SelectedIndex = _prefs.EnemyCorpses switch { 3 => 1, 5 => 2, 10 => 3, _ => 0 };
        StripPicker.SelectedIndex = _prefs.StripVanilla ? 1 : 0;
        KeysPicker.SelectedIndex = _prefs.LevelKeys ? 1 : 0;
        ElsewherePicker.SelectedIndex = _prefs.KeysElsewhere ? 1 : 0;
        TrapPicker.SelectedIndex = _prefs.TrapPercentage switch
        {
            10 => 1,
            25 => 2,
            50 => 3,
            _ => 0,
        };
        _loading = false;
        Paint();
    }

    void Changed(object sender, RoutedEventArgs e) => Pull();

    void Pull()
    {
        if (_loading || _prefs == null)
            return;
        var slot = SlotBox.Text.Trim();
        if (slot.Length > 0)
            _prefs.Slot = slot;
        _prefs.LocationScope = ScopePicker.SelectedIndex switch
        {
            0 => "key",
            2 => "plus_safes",
            3 => "plus_containers",
            4 => "everything",
            _ => "key_resources",
        };
        _prefs.StartingKit = KitPicker.SelectedIndex switch
        {
            0 => "none",
            1 => "basic",
            _ => "full",
        };
        _prefs.Balancing = BalancePicker.SelectedIndex switch
        {
            0 => "disabled",
            2 => "extreme",
            _ => "normal",
        };
        _prefs.Accessibility = AccessPicker.SelectedIndex == 1 ? "minimal" : "full";
        _prefs.LittleSisters = SistersPicker.SelectedIndex == 1;
        _prefs.ContainerPercentage = ContainerPicker.SelectedIndex switch { 0 => 25, 1 => 50, 2 => 75, _ => 100 };
        _prefs.ShopChecks = Math.Max(0, ShopChecksPicker.SelectedIndex) + 1;
        (_prefs.ShopPriceMin, _prefs.ShopPriceMax) = PricePicker.SelectedIndex switch { 0 => (0, 0), 1 => (5, 30), 3 => (30, 150), _ => (10, 60) };
        _prefs.ShopInflation = InflationPicker.SelectedIndex switch { 0 => 0, 2 => 30, 3 => 50, _ => 15 };
        _prefs.ProgressionInMachines = MachProgPicker.SelectedIndex == 1;
        _prefs.EnemyCorpses = CorpsePicker.SelectedIndex switch { 1 => 3, 2 => 5, 3 => 10, _ => 0 };
        _prefs.StripVanilla = StripPicker.SelectedIndex == 1;
        _prefs.LevelKeys = KeysPicker.SelectedIndex == 1;
        _prefs.KeysElsewhere = ElsewherePicker.SelectedIndex == 1;
        _prefs.TrapPercentage = TrapPicker.SelectedIndex switch
        {
            1 => 10,
            2 => 25,
            3 => 50,
            _ => 0,
        };
        Paint();
    }

    void Paint()
    {
        if (_prefs == null)
            return;
        TotalText.Text = Lang.TF("Catalogue : {0} emplacements (filtrés par location_scope à la génération).", _all);
        Preview.Text = YamlFile.Build(_prefs);
    }

    bool Store()
    {
        if (!Ready())
            return false;
        var path = YamlFile.Save(_prefs!);
        _prefs!.RememberYaml(path);
        _prefs.Save();
        _slotChanged!(_prefs.Slot);
        YamlPathText.Text = path;
        _status!(Phrase.Of("YAML enregistré : {0}", Path.GetFileName(path)));
        return true;
    }

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (!Ready())
            return;
        Clipboard.SetText(YamlFile.Build(_prefs!));
        _status!(Phrase.Of("YAML copié dans le presse-papiers."));
    }

    void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (!Ready())
            return;
        var dlg = new SaveFileDialog
        {
            FileName = YamlFile.FileName(_prefs!.Slot),
            Filter = "YAML Archipelago (*.yaml)|*.yaml",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        if (dlg.ShowDialog() != true)
            return;
        YamlFile.Write(dlg.FileName, _prefs);
        _prefs.RememberYaml(dlg.FileName);
        _prefs.Save();
        _slotChanged!(_prefs.Slot);
        _status!(Phrase.Of("YAML enregistré : {0}", Path.GetFileName(dlg.FileName)));
    }

    void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (_prefs == null || !File.Exists(_prefs.LastYamlPath))
        {
            _status?.Invoke(Phrase.Of("Enregistre d'abord le YAML."));
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + _prefs.LastYamlPath + "\"") { UseShellExecute = true });
    }

    bool Ready()
    {
        Pull();
        if (_prefs == null || _prefs.Slot.Trim().Length == 0 || char.IsWhiteSpace(_prefs.Slot[0]))
        {
            _status?.Invoke(Phrase.Of("Indique un nom de slot (1 à 16 caractères)."));
            return false;
        }
        return true;
    }
}
