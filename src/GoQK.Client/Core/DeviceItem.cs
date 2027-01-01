using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GoQK.Client.Core;

public sealed class DeviceItem : INotifyPropertyChanged
{
    private string _status = "待连接";
    private bool _online;
    private int _width;
    private int _height;

    public string Serial { get; init; } = "";
    public string Name { get; init; } = "";
    public string Ip { get; init; } = "";
    public string Model { get; set; } = "";
    public string Android { get; set; } = "";
    public bool Wireless { get; init; }

    public bool Online
    {
        get => _online;
        set { if (_online != value) { _online = value; OnPropertyChanged(); } }
    }

    public string Status
    {
        get => _status;
        set { if (_status != value) { _status = value; OnPropertyChanged(); } }
    }

    public int Width
    {
        get => _width;
        set { if (_width != value) { _width = value; OnPropertyChanged(); } }
    }

    public int Height
    {
        get => _height;
        set { if (_height != value) { _height = value; OnPropertyChanged(); } }
    }

    public string Title => !string.IsNullOrWhiteSpace(Name) && Name != Serial ? Name : Model;

    public string Caption => Wireless ? "无线 ADB" : "有线 ADB";

    public event PropertyChangedEventHandler? PropertyChanged;

    public void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
