using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Sharing;
using DeckHost.Core.Sharing;
using DeckHost.Device.Hid;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace DeckHost.App.ViewModels;

/// <summary>
/// Sharing a USB device from the device creator: asks for the maker and the model, since those are the device's name for everyone,
/// shows what goes along, and opens the form on GitHub with it filled in. DeckHost itself sends nothing.
/// </summary>
public sealed partial class ShareDeviceViewModel : ViewModelBase
{
    private readonly HidDeviceDescription _device;
    private readonly PrivateText _privateText;
    private string _maker;
    private string _model;

    /// <param name="maker">What the device says its maker is, when it is plugged in.</param>
    internal ShareDeviceViewModel(HidDeviceDescription device, SharedDeviceFinder? shared = null, string? maker = null, PrivateText? privateText = null)
    {
        _device = device;
        _privateText = privateText ?? PrivateText.Here;
        _maker = Cut(device.Maker ?? maker, SharedDevice.LongestMaker);
        _model = Cut(device.Model, SharedDevice.LongestModel);
        Controls = [.. SharedDevice.From(device, string.Empty, string.Empty).Controls.Select(static control => new ShareControl(Numbered(control.Name), control.Input.Describe()))];
        Loading = shared is null ? Task.CompletedTask : FindListedAsync(shared);
        Refresh();
    }

    private static string Cut(string? text, int longest) => text is null ? string.Empty : text.Length <= longest ? text : text[..longest];

    /// <summary>Looking for the device in the list.</summary>
    internal Task Loading { get; }

    /// <summary>The user's own name for it, which stays here.</summary>
    public string OwnName => _device.Name;

    public string Maker
    {
        get => _maker;
        set
        {
            if (SetProperty(ref _maker, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    public string Model
    {
        get => _model;
        set
        {
            if (SetProperty(ref _model, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    public string Notes
    {
        get;
        set
        {
            if (SetProperty(ref field, value ?? string.Empty))
            {
                Refresh();
            }
        }
    } = string.Empty;

    /// <summary>The name shown with it. Not filled in: the name on the computer isn't one to publish.</summary>
    public string Author { get; set => SetProperty(ref field, value ?? string.Empty); } = string.Empty;

    public static int MakerLength => SharedDevice.LongestMaker;

    public static int ModelLength => SharedDevice.LongestModel;

    public static int NotesLength => SharedDevice.LongestNotes;

    public static int AuthorLength => SharedDevice.LongestAuthor;

    public IReadOnlyList<ShareControl> Controls { get; }

    public string UsbIds => $"{_device.VendorId:X4}:{_device.ProductId:X4}" + (_device.UsbName is { } name ? $" ({name})" : string.Empty);

    /// <summary>Devices in the list with the same USB ids: likely this one.</summary>
    public IReadOnlyList<SharedDevice> Listed
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(HasListed));
            }
        }
    } = [];

    public bool HasListed => Listed.Count > 0;

    /// <summary>What happens when it is in the list already; empty when it isn't.</summary>
    public string ListedNote { get; private set => SetProperty(ref field, value); } = string.Empty;

    public bool HasListedNote => ListedNote.Length > 0;

    /// <summary>Why it can't be shared yet; empty when it can.</summary>
    public string Problem { get; private set => SetProperty(ref field, value); } = string.Empty;

    public bool HasProblem => Problem.Length > 0;

    public bool CanShare => Problem.Length == 0;

    /// <summary>What happened after Share on GitHub.</summary>
    public string Result
    {
        get;
        internal set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(HasResult));
            }
        }
    } = string.Empty;

    public bool HasResult => Result.Length > 0;

    internal SharedDevice ToShare() => SharedDevice.From(_device, Maker.Trim(), Model.Trim(), Author, Notes);

    /// <summary>It is this one from the list: the same maker and model, so it is improved instead of added twice.</summary>
    [RelayCommand]
    private void IsThis(SharedDevice listed) => (Maker, Model) = (listed.Maker, listed.Model);

    private async Task FindListedAsync(SharedDeviceFinder shared)
    {
        try
        {
            Listed = [.. (await shared.ListAsync()).Where(device => device.VendorId == _device.VendorId && device.ProductId == _device.ProductId)];
            Refresh();
        }
        catch (Exception ex) when (ex is HttpRequestException or System.IO.IOException or OperationCanceledException or ObjectDisposedException or SharedDeviceException)
        {
            // Offline: the check on GitHub finds it.
        }
    }

    private void Refresh()
    {
        Result = string.Empty;
        var id = SharedDevice.MakeId(Maker, Model);
        ListedNote = Listed.Any(device => device.Id == id) ? T("This device is in the list already. Yours is then an improvement of it.") : string.Empty;
        var named = _device.Controls.FirstOrDefault(control => _privateText.IsIn(control.Name));
        Problem = Maker.Trim().Length == 0 || Model.Trim().Length == 0 || id.Length == 0 ? T("Fill in the maker and the model. They are on the device or its box.")
            : _privateText.IsIn(Maker) || _privateText.IsIn(Model) || _privateText.IsIn(Notes) ? T("There is something private in it, such as your name or an e-mail address. Take it out first.")
            : named is not null ? T($"The name of {named.Name} looks private. Change it with Edit first.")
            : string.Empty;
        OnPropertyChanged(nameof(HasListedNote));
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(CanShare));
    }
}

/// <summary>A key or knob in the list of what is shared.</summary>
public sealed record ShareControl(string Name, string Where);
