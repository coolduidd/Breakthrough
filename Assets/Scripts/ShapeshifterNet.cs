using Unity.Netcode;
using UnityEngine;

namespace Breakthrough
{
    /// <summary>
    /// Shares the shapeshifter in an online room. Usually the host's copy decides everything (ShapeshifterHunter runs
    /// there) and this sends what it is becoming, what it is doing and who it is after, so every other machine shows the
    /// same: the shapeshifting puff, the stare, the shriek, the lunge. Its walk, breathing and sounds are animated on
    /// each machine from that, and where it is comes from its NetworkTransform.
    /// A player can also become the monster: they then own it and walk it themselves (see MonsterControl), and the host
    /// checks every grab before everyone sees the victim torn apart (see Gore).
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Shapeshifter), typeof(ShapeshifterHunter))]
    public class ShapeshifterNet : NetworkBehaviour
    {
        public static ShapeshifterNet Instance { get; private set; }

        [Header("A player as the monster")]
        [Tooltip("Furthest a grab can reach, measured on the host from the monster to the victim's head, in metres.")]
        [SerializeField] float grabReach = 2.2f;
        [SerializeField] float grabCooldown = 0.9f;

        // Declared in this order so a joining machine has the target before the state that stares at it.
        readonly NetworkVariable<ulong> target = new NetworkVariable<ulong>(ShapeshifterHunter.NoTarget);
        readonly NetworkVariable<byte> form = new NetworkVariable<byte>(1);
        readonly NetworkVariable<byte> state = new NetworkVariable<byte>(0);
        readonly NetworkVariable<ulong> controller = new NetworkVariable<ulong>(ShapeshifterHunter.NoTarget);

        Shapeshifter shifter;
        ShapeshifterHunter hunter;
        float lookCheckAt, nextGrab, catchingUntil;
        ulong grabbed = ShapeshifterHunter.NoTarget;

        public int SharedForm => form.Value;
        public ShapeshifterHunter.State SharedState => (ShapeshifterHunter.State)state.Value;
        public ulong SharedTarget => target.Value;
        /// <summary>The client playing as the monster, or NoTarget when it's the AI.</summary>
        public ulong Controller => IsSpawned ? controller.Value : ShapeshifterHunter.NoTarget;
        public bool HasPlayerMonster => IsSpawned && controller.Value != ShapeshifterHunter.NoTarget;
        /// <summary>True when you are the one playing as the monster.</summary>
        public bool IsLocalController => HasPlayerMonster && controller.Value == NetworkManager.LocalClientId;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Instance = null;

        void Awake()
        {
            Instance = this;
            shifter = GetComponent<Shapeshifter>();
            hunter = GetComponent<ShapeshifterHunter>();
        }

        public override void OnNetworkSpawn()
        {
            controller.OnValueChanged += OnController;
            hunter.PlayerControlled = controller.Value != ShapeshifterHunter.NoTarget;
            if (IsServer)
            {
                NetworkManager.OnClientDisconnectCallback += OnClientLeft;
                Publish();
                return;
            }
            target.OnValueChanged += OnTarget;
            form.OnValueChanged += OnForm;
            state.OnValueChanged += OnState;
            // Joining mid-game: snap to how it is now, without replaying its last shriek.
            shifter.SetForm(form.Value);
            hunter.ShowRemoteState((ShapeshifterHunter.State)state.Value, HeadOf(target.Value), false);
        }

        public override void OnNetworkDespawn()
        {
            controller.OnValueChanged -= OnController;
            target.OnValueChanged -= OnTarget;
            form.OnValueChanged -= OnForm;
            state.OnValueChanged -= OnState;
            if (NetworkManager != null) NetworkManager.OnClientDisconnectCallback -= OnClientLeft;
            hunter.PlayerControlled = false;
        }

        public override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        void Update()
        {
            if (!IsSpawned) return;
            if (IsServer)
            {
                if (controller.Value != ShapeshifterHunter.NoTarget) ShowWhatThePlayerDoes();
                Publish();
                return;
            }
            // The player it's after may have spawned here a moment after it picked them.
            if (Time.time >= lookCheckAt)
            {
                lookCheckAt = Time.time + 0.5f;
                if (target.Value != ShapeshifterHunter.NoTarget) hunter.ShowRemoteTarget(HeadOf(target.Value));
            }
        }

        // Only changed values are sent.
        void Publish()
        {
            target.Value = controller.Value != ShapeshifterHunter.NoTarget ? (Time.time < catchingUntil ? grabbed : ShapeshifterHunter.NoTarget) : hunter.TargetId;
            form.Value = (byte)shifter.TargetForm;
            state.Value = (byte)hunter.CurrentState;
        }

        // Server: with a player in charge, its state follows what they do, so everyone hears and sees the right thing.
        void ShowWhatThePlayerDoes()
        {
            if (Time.time < catchingUntil) return;
            var wanted = shifter.TargetForm == 0 ? ShapeshifterHunter.State.Hunting : ShapeshifterHunter.State.Lurking;
            if (hunter.CurrentState != wanted) hunter.ShowRemoteState(wanted, null, false);
        }

        void OnController(ulong previous, ulong current) => hunter.PlayerControlled = current != ShapeshifterHunter.NoTarget;
        void OnTarget(ulong previous, ulong current) => hunter.ShowRemoteTarget(HeadOf(current));
        void OnForm(byte previous, byte current) => shifter.ShiftTo(current);
        void OnState(byte previous, byte current) => hunter.ShowRemoteState((ShapeshifterHunter.State)current, HeadOf(target.Value), true);

        // ------------------------------------------------------------------ becoming the monster

        /// <summary>Asks to become the monster (true) or to stop being it (false).</summary>
        public void RequestControl(bool take)
        {
            if (IsSpawned) ControlRpc(take);
        }

        [Rpc(SendTo.Server)]
        void ControlRpc(bool take, RpcParams rpcParams = default)
        {
            ulong who = rpcParams.Receive.SenderClientId;
            var player = PlayerOf(who);
            if (player == null) return;
            if (take)
            {
                if (controller.Value != ShapeshifterHunter.NoTarget) return;   // somebody already is
                controller.Value = who;
                player.SetMonster(true);
                if (NetworkObject.OwnerClientId != who) NetworkObject.ChangeOwnership(who);
            }
            else if (controller.Value == who) Release();
        }

        void Release()
        {
            var player = PlayerOf(controller.Value);
            if (player != null) player.SetMonster(false);
            controller.Value = ShapeshifterHunter.NoTarget;
            catchingUntil = 0f;
            if (NetworkObject.OwnerClientId != NetworkManager.ServerClientId) NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);
        }

        void OnClientLeft(ulong clientId)
        {
            if (IsServer && controller.Value == clientId) Release();
        }

        // ------------------------------------------------------------------ what the player-monster does

        /// <summary>You (the monster) change into this form: 0 is the true form, the rest are props.</summary>
        public void RequestShift(int toForm)
        {
            if (IsLocalController) ShiftRpc((byte)Mathf.Clamp(toForm, 0, 255));
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void ShiftRpc(byte toForm)
        {
            if (controller.Value == ShapeshifterHunter.NoTarget) return;
            shifter.ShiftTo(Mathf.Clamp(toForm, 0, shifter.FormCount - 1));
        }

        /// <summary>You (the monster) grab a player and tear that part off them.</summary>
        public void RequestGrab(NetworkPlayer victim, BodyPart part, Vector3 pull)
        {
            if (IsLocalController && victim != null) GrabRpc(victim.OwnerClientId, (byte)part, pull);
        }

        // The host checks it: the monster is itself, not too soon, close enough, nothing in between, and they're catchable.
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void GrabRpc(ulong victimId, byte part, Vector3 pull)
        {
            if (controller.Value == ShapeshifterHunter.NoTarget || victimId == controller.Value) return;
            if (shifter.TargetForm != 0 || shifter.IsShifting || Time.time < nextGrab) return;
            var victim = PlayerOf(victimId);
            if (victim == null || !victim.IsCatchable) return;
            Vector3 to = victim.Head.position - transform.position;
            if (new Vector2(to.x, to.z).magnitude > grabReach || to.y > 2.6f || to.y < -0.6f) return;
            if (Physics.Linecast(transform.position + Vector3.up * 0.9f, victim.Head.position, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) return;
            nextGrab = Time.time + grabCooldown;
            grabbed = victimId;
            catchingUntil = Time.time + 0.9f;
            hunter.ShowRemoteState(ShapeshifterHunter.State.Catching, victim.Head, true);   // lunge and scream, everywhere
            if (pull.sqrMagnitude > 4f) pull = pull.normalized * 2f;
            GoreRpc(victimId, (byte)Mathf.Min(part, (byte)BodyPart.Body), pull);
            victim.Catch(null);
        }

        [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
        void GoreRpc(ulong victimId, byte part, Vector3 pull)
        {
            var victim = PlayerOf(victimId);
            if (victim == null || Gore.Instance == null) return;
            if (victim.IsOwner) Gore.Instance.RipLocal((BodyPart)part, pull);
            else Gore.Instance.RipAvatar(victim, (BodyPart)part, pull);
        }

        // ------------------------------------------------------------------ helpers

        static NetworkPlayer PlayerOf(ulong clientId)
        {
            if (clientId == ShapeshifterHunter.NoTarget) return null;
            foreach (var p in NetworkPlayer.All)
                if (p != null && p.IsSpawned && p.OwnerClientId == clientId) return p;
            return null;
        }

        static Transform HeadOf(ulong clientId)
        {
            var p = PlayerOf(clientId);
            return p != null ? p.Head : null;
        }
    }
}
