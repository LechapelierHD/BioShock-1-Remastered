using System.ComponentModel;
using System.Windows.Media;

namespace Bs1.AP.Client;

sealed class CheckRow : INotifyPropertyChanged
{
    public CheckRow(Place place, int regionIndex)
    {
        Id = place.Id;
        Name = place.Name;
        Region = place.Region;
        Short = place.Short;
        RegionIndex = regionIndex;
    }

    public long Id { get; }
    public string Name { get; }
    public string Region { get; }
    public string Short { get; }
    public int RegionIndex { get; }

    bool _checked;

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value)
                return;
            _checked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));
        }
    }

    bool _hinted;

    public bool Hinted
    {
        get => _hinted;
        set
        {
            if (_hinted == value)
                return;
            _hinted = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Hinted)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));
        }
    }

    public string State => _checked ? Lang.T("fait") : _hinted ? "★ " + Lang.T("indice") : Lang.T("ouvert");

    public void RefreshState() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));

    public event PropertyChangedEventHandler? PropertyChanged;
}

sealed class ItemRow
{
    public ItemRow(int index, string name, string from, Brush color)
    {
        Index = index;
        Name = name;
        From = from;
        Color = color;
    }

    public int Index { get; }
    public string Name { get; }
    public string From { get; }
    public Brush Color { get; }
}
