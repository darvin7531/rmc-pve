using Content.Client._RMC14.LinkAccount;
using Content.Client._RMC14.Lobby;
using Content.Shared.GameTicking;
using Content.Client.Audio;
using Content.Client.GameTicking.Managers;
using Content.Client.LateJoin;
using Content.Client.Lobby.UI;
using Content.Client.Message;
using Content.Client.Playtime;
using Content.Client.UserInterface.Systems.Chat;
using Content.Client.Voting;
using Content.Shared._RMC14.CCVar;
using Content.Shared.CCVar;
using Robust.Client;
using Robust.Client.Console;
using Robust.Client.ResourceManagement;
using Robust.Client.State;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;

namespace Content.Client.Lobby
{
    public sealed partial class LobbyState : State
    {
        [Dependency] private IBaseClient _baseClient = default!;
        [Dependency] private IConfigurationManager _cfg = default!;
        [Dependency] private IClientConsoleHost _consoleHost = default!;
        [Dependency] private IEntityManager _entityManager = default!;
        [Dependency] private IResourceCache _resourceCache = default!;
        [Dependency] private IUserInterfaceManager _userInterfaceManager = default!;
        [Dependency] private IGameTiming _gameTiming = default!;
        [Dependency] private IVoteManager _voteManager = default!;
        [Dependency] private ClientsidePlaytimeTrackingManager _playtimeTracking = default!;

        // RMC14
        [Dependency] private LinkAccountManager _linkAccount = default!;

        private ClientGameTicker _gameTicker = default!;
        private ContentAudioSystem _contentAudioSystem = default!;

        protected override Type? LinkedScreenType { get; } = typeof(LobbyGui);
        public LobbyGui? Lobby;

        protected override void Startup()
        {
            if (_userInterfaceManager.ActiveScreen == null)
            {
                return;
            }

            Lobby = (LobbyGui) _userInterfaceManager.ActiveScreen;

            var chatController = _userInterfaceManager.GetUIController<ChatUIController>();
            _gameTicker = _entityManager.System<ClientGameTicker>();
            _contentAudioSystem = _entityManager.System<ContentAudioSystem>();
            _contentAudioSystem.LobbySoundtrackChanged += UpdateLobbySoundtrackInfo;

            chatController.SetMainChat(true);

            _voteManager.SetPopupContainer(Lobby.VoteContainer);
            LayoutContainer.SetAnchorPreset(Lobby, LayoutContainer.LayoutPreset.Wide);

            var lobbyNameCvar = _cfg.GetCVar(CCVars.ServerLobbyName);
            var serverName = _baseClient.GameInfo?.ServerName ?? string.Empty;

            Lobby.ServerName.Text = string.IsNullOrEmpty(lobbyNameCvar)
                ? Loc.GetString("ui-lobby-title", ("serverName", serverName))
                : lobbyNameCvar;


            Lobby.RightSide.SetWidth = _cfg.GetCVar(CCVars.ServerLobbyRightPanelWidth);

            UpdateLobbyUi();

            Lobby.CharacterPreview.CharacterSetupButton.OnPressed += OnSetupPressed;
            Lobby.CharacterPreview.PatronPerks.OnPressed += OnPatronPerksPressed;
            Lobby.ReadyButton.OnPressed += OnReadyPressed;
            Lobby.ReadyButton.OnToggled += OnReadyToggled;

            _gameTicker.InfoBlobUpdated += UpdateLobbyUi;
            _gameTicker.LobbyStatusUpdated += LobbyStatusUpdated;
            _gameTicker.LobbyLateJoinStatusUpdated += LobbyLateJoinStatusUpdated;
            _gameTicker.LobbyJobsAvailableUpdated += OnJobsUpdated;

            // RMC14
            Lobby.JoinFaxResponderButton.OnPressed += _ =>
                _userInterfaceManager.GetUIController<RMCLobbyUIController>().OpenJoinFaxResponderWindow();
            Lobby.JoinXenoButton.OnPressed += _ =>
                _userInterfaceManager.GetUIController<RMCLobbyUIController>().OpenJoinXenoWindow();
            Lobby.JoinXenoButton.AddStyleClass("OpenRight");
            _cfg.OnValueChanged(RMCCVars.RMCFaxRespondersEnabled, OnFaxRespondersEnabledChanged);
        }

        protected override void Shutdown()
        {
            var chatController = _userInterfaceManager.GetUIController<ChatUIController>();
            chatController.SetMainChat(false);
            _gameTicker.InfoBlobUpdated -= UpdateLobbyUi;
            _gameTicker.LobbyStatusUpdated -= LobbyStatusUpdated;
            _gameTicker.LobbyLateJoinStatusUpdated -= LobbyLateJoinStatusUpdated;
            _gameTicker.LobbyJobsAvailableUpdated -= OnJobsUpdated;
            _contentAudioSystem.LobbySoundtrackChanged -= UpdateLobbySoundtrackInfo;
            _cfg.UnsubValueChanged(RMCCVars.RMCFaxRespondersEnabled, OnFaxRespondersEnabledChanged); // RMC14

            _voteManager.ClearPopupContainer();

            Lobby!.CharacterPreview.CharacterSetupButton.OnPressed -= OnSetupPressed;
            Lobby.CharacterPreview.PatronPerks.OnPressed -= OnPatronPerksPressed;
            Lobby!.ReadyButton.OnPressed -= OnReadyPressed;
            Lobby!.ReadyButton.OnToggled -= OnReadyToggled;

            Lobby = null;
        }

        public void SwitchState(LobbyGui.LobbyGuiState state)
        {
            // Yeah I hate this but LobbyState contains all the badness for now.
            Lobby?.SwitchState(state);
        }

        private void OnSetupPressed(BaseButton.ButtonEventArgs args)
        {
            SetReady(false);
            Lobby?.SwitchState(LobbyGui.LobbyGuiState.CharacterSetup);
        }

        private void OnPatronPerksPressed(BaseButton.ButtonEventArgs obj)
        {
            _userInterfaceManager.GetUIController<LinkAccountUIController>().TogglePatronPerksWindow();
        }

        private void OnReadyPressed(BaseButton.ButtonEventArgs args)
        {
            if (!_gameTicker.IsGameStarted)
            {
                return;
            }

            if (_gameTicker.IsWaypoint)
            {
                if (!_gameTicker.DisallowedLateJoin && WaypointStation() is { } station)
                    _consoleHost.ExecuteCommand($"joingame {SharedGameTicker.FallbackOverflowJob.Id} {station}");
                return;
            }

            new LateJoinGui().OpenCentered();
        }

        private void OnReadyToggled(BaseButton.ButtonToggledEventArgs args)
        {
            SetReady(args.Pressed);
        }

        public override void FrameUpdate(FrameEventArgs e)
        {
            if (_gameTicker.IsGameStarted)
            {
                Lobby!.StartTime.Text = string.Empty;
                var roundTime = _gameTiming.CurTime.Subtract(_gameTicker.RoundStartTimeSpan);
                Lobby!.StationTime.Text = Loc.GetString(_gameTicker.IsWaypoint ? "rmc-pve-round-time" : "lobby-state-player-status-round-time", ("hours", roundTime.Hours), ("minutes", roundTime.Minutes));
                return;
            }

            Lobby!.StationTime.Text = Loc.GetString(_gameTicker.IsWaypoint ? "rmc-pve-waiting" : "lobby-state-player-status-round-not-started");
            string text;

            if (_gameTicker.Paused)
            {
                text = Loc.GetString(_gameTicker.IsWaypoint ? "rmc-pve-pause" : "lobby-state-paused");
            }
            else if (_gameTicker.StartTime < _gameTiming.CurTime)
            {
                Lobby!.StartTime.Text = Loc.GetString(_gameTicker.IsWaypoint ? "rmc-pve-soon" : "lobby-state-soon");
                return;
            }
            else
            {
                var difference = _gameTicker.StartTime - _gameTiming.CurTime;
                var seconds = difference.TotalSeconds;
                if (seconds < 0)
                {
                    text = Loc.GetString(seconds < -5 ? "lobby-state-right-now-question" : "lobby-state-right-now-confirmation");
                }
                else if (difference.TotalHours >= 1)
                {
                    text = $"{Math.Floor(difference.TotalHours)}:{difference.Minutes:D2}:{difference.Seconds:D2}";
                }
                else
                {
                    text = $"{difference.Minutes}:{difference.Seconds:D2}";
                }
            }

            Lobby!.StartTime.Text = Loc.GetString(_gameTicker.IsWaypoint ? "rmc-pve-countdown" : "lobby-state-round-start-countdown-text", ("timeLeft", text));
        }

        private void LobbyStatusUpdated()
        {
            UpdateLobbyBackground();
            UpdateLobbyUi();
        }

        // RMC14
        private void OnFaxRespondersEnabledChanged(bool enabled)
        {
            if (Lobby == null)
                return;

            Lobby.JoinFaxResponderButton.Visible = !_gameTicker.IsWaypoint && enabled && _gameTicker.IsGameStarted;
        }

        private NetEntity? WaypointStation()
        {
            foreach (var (station, jobs) in _gameTicker.JobsAvailable)
            {
                if (jobs.TryGetValue(SharedGameTicker.FallbackOverflowJob, out var slots) && slots != 0)
                    return station;
            }
            return null;
        }

        private void OnJobsUpdated(object _)
        {
            if (_gameTicker.IsWaypoint && _gameTicker.IsGameStarted)
                LobbyLateJoinStatusUpdated();
        }

        private void LobbyLateJoinStatusUpdated()
        {
            var blocked = _gameTicker.DisallowedLateJoin;
            if (_gameTicker.IsWaypoint)
            {
                if (!_gameTicker.IsGameStarted)
                    return;
                blocked |= WaypointStation() == null;
                Lobby!.ReadyButton.Text = Loc.GetString(blocked ? "rmc-pve-unavailable" : "rmc-pve-join");
            }
            Lobby!.ReadyButton.Disabled = blocked;
        }

        private void UpdateLobbyUi()
        {
            var waypoint = _gameTicker.IsWaypoint;
            if (Lobby!.Waypoint.Visible != waypoint)
            {
                Lobby.SetWaypoint(waypoint);
                Lobby.RightSide.SetWidth = waypoint ? 480 : _cfg.GetCVar(CCVars.ServerLobbyRightPanelWidth);
                _userInterfaceManager.GetUIController<LobbyUIController>().RefreshLobbyPreview();
            }
            Lobby.CharacterPreview.PatronPerks.Visible = !waypoint && _linkAccount.CanViewPatronPerks();

            if (_gameTicker.IsGameStarted)
            {
                if (waypoint)
                    LobbyLateJoinStatusUpdated();
                else
                    Lobby.ReadyButton.Text = Loc.GetString("lobby-state-ready-button-join-state");
                Lobby!.ReadyButton.ToggleMode = false;
                Lobby!.ReadyButton.Pressed = false;
                Lobby!.ObserveButton.Disabled = false;

                Lobby.JoinXenoButton.Visible = !waypoint && _cfg.GetCVar(RMCCVars.RMCXenoJoinEnabled);
                if (Lobby.JoinXenoButton.Visible)
                    Lobby.ReadyButton.AddStyleClass("OpenLeft");
                else
                    Lobby.ReadyButton.RemoveStyleClass("OpenLeft");
                Lobby.JoinFaxResponderButton.Visible = !waypoint && _cfg.GetCVar(RMCCVars.RMCFaxRespondersEnabled);
            }
            else
            {
                Lobby!.StartTime.Text = string.Empty;
                Lobby.ReadyButton.Text = waypoint
                    ? Loc.GetString(_gameTicker.AreWeReady ? "rmc-pve-unready" : "rmc-pve-ready")
                    : Loc.GetString(_gameTicker.AreWeReady ? "lobby-state-player-status-ready" : "lobby-state-player-status-not-ready");
                Lobby!.ReadyButton.ToggleMode = true;
                Lobby!.ReadyButton.Disabled = false;
                Lobby!.ReadyButton.Pressed = _gameTicker.AreWeReady;
                Lobby!.ObserveButton.Disabled = true;

                // RMC14
                Lobby.ReadyButton.RemoveStyleClass("OpenLeft");
                Lobby.JoinFaxResponderButton.Visible = false;
                Lobby.JoinXenoButton.Visible = false;
            }

            if (_gameTicker.ServerInfoBlob != null)
            {
                Lobby!.ServerInfo.SetInfoBlob(_gameTicker.ServerInfoBlob);
            }

            var minutesToday = _playtimeTracking.PlaytimeMinutesToday;
            if (minutesToday > 60)
            {
                Lobby!.PlaytimeComment.Visible = false; // RMC14

                var hoursToday = Math.Round(minutesToday / 60f, 1);

                var chosenString = minutesToday switch
                {
                    < 180 => "lobby-state-playtime-comment-normal",
                    < 360 => "lobby-state-playtime-comment-concerning",
                    < 720 => "lobby-state-playtime-comment-grasstouchless",
                    _ => "lobby-state-playtime-comment-selfdestructive"
                };

                Lobby.PlaytimeComment.SetMarkup(Loc.GetString(chosenString, ("hours", hoursToday)));
            }
            else
                Lobby!.PlaytimeComment.Visible = false;
        }

        private void UpdateLobbySoundtrackInfo(LobbySoundtrackChangedEvent ev)
        {
            if (ev.SoundtrackFilename == null)
            {
                Lobby!.LobbySong.SetMarkup(Loc.GetString("lobby-state-song-no-song-text"));
            }
            else if (
                ev.SoundtrackFilename != null
                && _resourceCache.TryGetResource<AudioResource>(ev.SoundtrackFilename, out var lobbySongResource)
                )
            {
                var lobbyStream = lobbySongResource.AudioStream;

                var title = string.IsNullOrEmpty(lobbyStream.Title)
                    ? Loc.GetString("lobby-state-song-unknown-title")
                    : lobbyStream.Title;

                var artist = string.IsNullOrEmpty(lobbyStream.Artist)
                    ? Loc.GetString("lobby-state-song-unknown-artist")
                    : lobbyStream.Artist;

                var markup = Loc.GetString("lobby-state-song-text",
                    ("songTitle", title),
                    ("songArtist", artist));

                Lobby!.LobbySong.SetMarkup(markup);
            }
        }

        private void UpdateLobbyBackground()
        {
            if (_gameTicker.LobbyBackground != null)
            {
                Lobby!.Background.Texture = _resourceCache.GetResource<TextureResource>(_gameTicker.LobbyBackground );
            }
            else
            {
                Lobby!.Background.Texture = null;
            }

        }

        private void SetReady(bool newReady)
        {
            if (_gameTicker.IsGameStarted)
            {
                return;
            }

            _consoleHost.ExecuteCommand($"toggleready {newReady}");
        }
    }
}
