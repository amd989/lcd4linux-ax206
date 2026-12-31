using System;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThemeEditor.Mcp;
using ThemeEditor.Models;

namespace ThemeEditor.ViewModels
{
    /// <summary>Turns the editor's MCP server on and off, and says how to connect to it.</summary>
    public partial class McpViewModel : ObservableObject
    {
        private readonly string _settingsPath;
        private readonly McpSettings _settings;
        private LocalMcpServer? _server;

        public McpViewModel() : this(McpSettings.DefaultPath)
        {
        }

        public McpViewModel(string settingsPath)
        {
            _settingsPath = settingsPath;
            _settings = McpSettings.Load(settingsPath);
            _dataDir = _settings.DataDir;
            _port = _settings.Port;
        }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(StatusText))]
        [NotifyPropertyChangedFor(nameof(ButtonText))]
        private bool _isOn;

        /// <summary>The folder that holds themes/ and fonts/.</summary>
        [ObservableProperty] private string? _dataDir;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Address))]
        [NotifyPropertyChangedFor(nameof(StatusText))]
        [NotifyPropertyChangedFor(nameof(Command))]
        private int _port;

        /// <summary>Why it couldn't be turned on.</summary>
        [ObservableProperty] private string? _error;

        public string Address => $"http://127.0.0.1:{Port}{McpEndpoint.Path}";

        public string StatusText => IsOn ? $"On, at {Address}, while the editor is open" : "Off";

        public string ButtonText => IsOn ? "Turn off" : "Turn on";

        /// <summary>What to run once to set up Claude Code.</summary>
        public string Command =>
            $"claude mcp add --scope user --transport http lcd4linux-themes {Address} --header \"Authorization: Bearer {_settings.Token}\"";

        /// <summary>Starts from the folder a theme is in, when none was chosen before.</summary>
        public void SuggestDataDir(string themePath)
        {
            if (DataDir == null && HasThemes(Theme.FindWorkspaceRoot(themePath))) DataDir = Theme.FindWorkspaceRoot(themePath);
        }

        /// <summary>Takes the folder with themes/ in it, or that themes folder itself.</summary>
        public void ChooseDataDir(string folder)
        {
            if (!HasThemes(folder) && Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) == "themes")
                folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) ?? folder;
            DataDir = folder;
            Error = null;
        }

        /// <summary>Turns it back on when it was on the last time the editor ran.</summary>
        public async Task RestoreAsync()
        {
            if (_settings.Enabled && !IsOn) await TurnOnAsync();
        }

        [RelayCommand]
        private Task ToggleAsync() => IsOn ? TurnOffAsync() : TurnOnAsync();

        private async Task TurnOnAsync()
        {
            Error = null;
            if (string.IsNullOrEmpty(DataDir))
            {
                Error = "Choose the folder with your themes first.";
                return;
            }
            if (!HasThemes(DataDir))
            {
                Error = $"There is no themes folder in {DataDir}.";
                return;
            }

            _settings.DataDir = DataDir;
            _settings.Port = Port;
            try
            {
                _server = await LocalMcpServer.StartAsync(_settings);
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException)
            {
                Error = $"Port {Port} can't be used. Another program has it, maybe a second Theme Editor. Close that or choose another port.";
                return;
            }
            IsOn = true;
            Remember(enabled: true);
        }

        private async Task TurnOffAsync()
        {
            Error = null;
            if (_server != null) await _server.DisposeAsync();
            _server = null;
            IsOn = false;
            Remember(enabled: false);
        }

        private void Remember(bool enabled)
        {
            _settings.Enabled = enabled;
            try
            {
                _settings.Save(_settingsPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Error = $"This won't be remembered: {ex.Message}";
            }
        }

        private static bool HasThemes(string folder) => Directory.Exists(Path.Combine(folder, "themes"));
    }
}
