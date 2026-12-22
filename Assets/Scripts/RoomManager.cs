using System;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Multiplayer;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Breakthrough
{
    /// <summary>
    /// Online rooms through Unity's Multiplayer Services: jump into any open public room (or start one), make a private
    /// room with a code to share, join a room by its code, and leave. Rooms are hosted by one of the players over Relay;
    /// the session starts Netcode for you. When the host leaves, the room ends and everyone carries on solo.
    /// Players sign in anonymously: no names, accounts or chat.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(NetworkManager))]
    public class RoomManager : MonoBehaviour
    {
        public enum Phase { Offline, Connecting, InRoom, Leaving }

        [Tooltip("Most players in one room, host included.")]
        [SerializeField, Range(2, 16)] int maxPlayers = 8;
        [Tooltip("Seconds to look for an open public room before starting a new one.")]
        [SerializeField] float quickJoinSeconds = 5f;

        const string VersionKey = "version";

        public static RoomManager Instance { get; private set; }
        public Phase Current { get; private set; }
        /// <summary>The room's code, to share with friends (public rooms have one too).</summary>
        public string Code => session?.Code ?? "";
        public bool IsPrivate => session != null && session.IsPrivate;
        public bool IsHost => session != null && session.IsHost;
        public int MaxPlayers => maxPlayers;
        public int PlayerCount => Current == Phase.InRoom ? Mathf.Max(1, NetworkPlayer.All.Count) : 0;
        /// <summary>What's going on, or what went wrong, in a few words for the terminal screen.</summary>
        public string Message { get; private set; } = "";
        public event Action Changed;

        // Rooms only match players running the same build.
        static string GameVersion => Application.version;

        NetworkManager network;
        ISession session;
        bool busy;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Instance = null;

        void Awake()
        {
            Instance = this;
            network = GetComponent<NetworkManager>();
#if UNITY_EDITOR
            // With domain reload off in the Editor, the NetworkManager can keep the scene manager of an earlier Play
            // session, which Netcode then tries to dispose a second time on the way out. Clear it while nothing runs.
            if (!network.IsListening && network.SceneManager != null)
                typeof(NetworkManager).GetProperty(nameof(NetworkManager.SceneManager))?.GetSetMethod(true)?.Invoke(network, new object[] { null });
#endif
        }

        void OnEnable()
        {
            network.OnServerStarted += OnServerStarted;
            network.OnClientStopped += OnClientStopped;
            NetworkPlayer.Joined += OnPlayersChanged;
            NetworkPlayer.Left += OnPlayersChanged;
        }

        void OnDisable()
        {
            if (network != null)
            {
                network.OnServerStarted -= OnServerStarted;
                network.OnClientStopped -= OnClientStopped;
            }
            NetworkPlayer.Joined -= OnPlayersChanged;
            NetworkPlayer.Left -= OnPlayersChanged;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (session != null) _ = LeaveQuietly(session);
            session = null;
        }

        // ------------------------------------------------------------------ what the terminal calls

        /// <summary>Joins any open public room, or starts a new one if there isn't one.</summary>
        public void QuickPlay() => Connect("FINDING A ROOM", async () =>
        {
            var quick = new QuickJoinOptions { CreateSession = true, Timeout = TimeSpan.FromSeconds(quickJoinSeconds) };
            quick.Filters.Add(new FilterOption(FilterField.StringIndex1, GameVersion, FilterOperation.Equal));
            return await MultiplayerService.Instance.MatchmakeSessionAsync(quick, NewRoomOptions(false));
        });

        /// <summary>Starts a private room that friends join with its code.</summary>
        public void CreatePrivate() => Connect("MAKING A ROOM", async () => await MultiplayerService.Instance.CreateSessionAsync(NewRoomOptions(true)));

        /// <summary>Joins the room with this code.</summary>
        public void JoinByCode(string code)
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return;
            Connect("JOINING " + code, async () => await MultiplayerService.Instance.JoinSessionByCodeAsync(code));
        }

        /// <summary>Leaves the room (if you're the host, the room ends for everyone).</summary>
        public async void Leave()
        {
            if (busy || session == null) return;
            busy = true;
            try { await LeaveRoom(""); }
            finally { busy = false; }
        }

        // ------------------------------------------------------------------ joining and leaving

        SessionOptions NewRoomOptions(bool isPrivate)
        {
            var options = new SessionOptions { MaxPlayers = maxPlayers, IsPrivate = isPrivate, Name = "Breakthrough" };
            options.SessionProperties[VersionKey] = new SessionProperty(GameVersion, VisibilityPropertyOptions.Public, PropertyIndex.String1);
            return options.WithRelayNetwork();
        }

        async void Connect(string doing, Func<Task<ISession>> connect)
        {
            if (busy) return;
            busy = true;
            try
            {
                if (session != null) await LeaveRoom("");   // switching rooms
                SetPhase(Phase.Connecting, doing);
                await SignIn();
                session = await connect();
                session.RemovedFromSession += OnRoomEnded;
                session.Deleted += OnRoomEnded;
                if (session.Properties.TryGetValue(VersionKey, out var version) && version.Value != GameVersion)
                {
                    await LeaveRoom("OLDER/NEWER GAME");
                    return;
                }
                SetPhase(Phase.InRoom, "");
            }
            catch (Exception e)
            {
                Debug.LogWarning("Breakthrough: couldn't get into a room. " + e.Message);
                var failed = session;
                session = null;
                if (failed != null) await LeaveQuietly(failed);
                StopNetwork();
                SetPhase(Phase.Offline, Explain(e));
            }
            finally { busy = false; }
        }

        static async Task SignIn()
        {
            if (UnityServices.State != ServicesInitializationState.Initialized) await UnityServices.InitializeAsync();
            if (!AuthenticationService.Instance.IsSignedIn) await AuthenticationService.Instance.SignInAnonymouslyAsync();
        }

        async Task LeaveRoom(string message)
        {
            var leaving = session;
            session = null;
            SetPhase(Phase.Leaving, "LEAVING");
            if (leaving != null) await LeaveQuietly(leaving);
            StopNetwork();
            SetPhase(Phase.Offline, message);
        }

        async Task LeaveQuietly(ISession s)
        {
            s.RemovedFromSession -= OnRoomEnded;
            s.Deleted -= OnRoomEnded;
            try
            {
                if (s.IsHost && s is IHostSession host) await host.DeleteAsync();   // the room ends for everyone
                else await s.LeaveAsync();
            }
            catch (Exception e) { Debug.LogWarning("Breakthrough: leaving the room: " + e.Message); }
        }

        void StopNetwork()
        {
            if (network != null && network.IsListening && !network.ShutdownInProgress) network.Shutdown();
        }

        // The host ended the room, or the service dropped us from it.
        void OnRoomEnded()
        {
            if (session == null) return;
            var ended = session;
            session = null;
            _ = LeaveQuietly(ended);
            StopNetwork();
            SetPhase(Phase.Offline, "THE ROOM ENDED");
        }

        // Netcode stopped on this machine without us asking (say the host's game closed).
        void OnClientStopped(bool wasHost)
        {
            if (busy || session == null) return;
            var lost = session;
            session = null;
            _ = LeaveQuietly(lost);
            SetPhase(Phase.Offline, "LOST THE ROOM");
        }

        // Players who join keep the basement they already have loaded (and their own body in it).
        void OnServerStarted()
        {
            if (network.SceneManager != null) network.SceneManager.SetClientSynchronizationMode(LoadSceneMode.Additive);
        }

        void OnPlayersChanged(NetworkPlayer p) => Changed?.Invoke();

        void SetPhase(Phase phase, string message)
        {
            Current = phase;
            Message = message ?? "";
            Changed?.Invoke();
        }

        static string Explain(Exception e)
        {
            string text = (e.Message ?? "").ToLowerInvariant();
            if (text.Contains("full")) return "THAT ROOM IS FULL";
            if (e is SessionException se)
            {
                switch (se.Error)
                {
                    case SessionError.SessionNotFound:
                    case SessionError.SessionDeleted:
                    case SessionError.InvalidSessionIdentifier:
                    case SessionError.InvalidParameter:
                        return "ROOM NOT FOUND";
                    case SessionError.RateLimitExceeded: return "TOO FAST - TRY AGAIN";
                    case SessionError.NotAuthorized: return "COULD NOT SIGN IN";
                }
            }
            if (text.Contains("not found") || text.Contains("404")) return "ROOM NOT FOUND";
            return "COULD NOT CONNECT";
        }
    }
}
