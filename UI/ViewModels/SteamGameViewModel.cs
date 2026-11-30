using Presence.Core;

namespace Presence.UI;

public sealed class SteamGameViewModel : ObservableObject
{
    private readonly Action<uint, bool> _onRpcToggled;
    private bool _isEnabledInRpc;
    private bool _isPlaying;

    public SteamGameViewModel(SteamGameEntry game, bool isEnabledInRpc, Action<uint, bool> onRpcToggled)
    {
        Game = game;
        _isEnabledInRpc = isEnabledInRpc;
        _onRpcToggled = onRpcToggled;
    }

    public SteamGameEntry Game { get; }
    public uint AppId => Game.AppId;
    public string AppIdText => Game.AppId.ToString();
    public string Name => Game.Name;
    public string TypeLabel => Game.Type;
    public bool IsInstalled => Game.IsInstalled;
    public bool IsLuaTools => Game.IsLuaTools;
    public bool IsOwned => Game.IsOwned;

    public string SourceLabel
    {
        get
        {
            if (Game.IsInstalled && Game.IsLuaTools)
            {
                return "Installed · Lua";
            }

            if (Game.IsInstalled)
            {
                return "Installed";
            }

            if (Game.IsLuaTools)
            {
                return "LuaTools";
            }

            return "Owned";
        }
    }

    public string SubDetail => Game.IsInstalled
        ? (!string.IsNullOrEmpty(Game.FormattedSize) ? Game.FormattedSize : "Installed")
        : string.Empty;

    public bool IsEnabledInRpc
    {
        get => _isEnabledInRpc;
        set
        {
            if (SetProperty(ref _isEnabledInRpc, value))
            {
                _onRpcToggled(Game.AppId, value);
            }
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        set => SetProperty(ref _isPlaying, value);
    }
}
