using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Breakthrough
{
    /// <summary>
    /// One player in an online room. The owner copies its own head and hands onto this object every frame (their
    /// NetworkTransforms carry them to everyone else); everyone else sees a furry, legless body with arms reaching to
    /// those hands. The server gives each player a fur colour nobody else in the room has, hears their hand slaps for
    /// the monster, and tells them when they've been caught. While a player is the monster, their body disappears.
    /// </summary>
    [DisallowMultipleComponent]
    public class NetworkPlayer : NetworkBehaviour, IHuntTarget
    {
        public const int ColorCount = 8;

        /// <summary>Every player spawned in the current room, on this machine.</summary>
        public static readonly List<NetworkPlayer> All = new List<NetworkPlayer>();
        /// <summary>This machine's own player while in a room.</summary>
        public static NetworkPlayer Local { get; private set; }
        public static event System.Action<NetworkPlayer> Joined, Left;
        /// <summary>Server only: a player's hand slapped something (player, contact point, hand speed in m/s).</summary>
        public static event System.Action<NetworkPlayer, Vector3, float> HandHeard;

        // Fur tints, multiplied into the fur texture. The first is the fur's own colour.
        static readonly Color[] Palette = {
            new Color(1.50f, 1.25f, 1.05f), new Color(0.72f, 1.02f, 1.65f), new Color(0.85f, 1.50f, 0.78f), new Color(1.75f, 0.82f, 0.70f),
            new Color(1.40f, 0.92f, 1.60f), new Color(1.70f, 1.50f, 0.62f), new Color(0.68f, 1.45f, 1.40f), new Color(0.62f, 0.60f, 0.66f) };
        static readonly string[] ColorNames = { "TAN", "BLUE", "GREEN", "RUST", "LILAC", "GOLD", "TEAL", "GREY" };

        [Header("Synced poses (each has an owner-authority NetworkTransform)")]
        [SerializeField] Transform head;
        [SerializeField] Transform leftHand, rightHand;

        [Header("The body other players see")]
        [Tooltip("Everything visible. Hidden for the owner, who sees their own arms instead.")]
        [SerializeField] GameObject[] visuals;
        [Tooltip("Renderers whose fur takes the player's colour.")]
        [SerializeField] Renderer[] tinted;
        [Tooltip("The fur material that gets tinted.")]
        [SerializeField] Material fur;

        [Header("Parts that can be torn off (by a player who is the monster)")]
        [SerializeField] Renderer[] headParts;
        [SerializeField] Renderer[] leftArmParts, rightArmParts;
        [SerializeField] Renderer[] bodyParts;

        [Header("Sounds")]
        [SerializeField] AudioSource leftTapSource, rightTapSource;
        [SerializeField] AudioClip[] taps;
        [Tooltip("Hand speed, in metres per second, that plays a tap at full volume.")]
        [SerializeField] float fullVolumeSpeed = 3f;

        [Header("Checks on what players send")]
        [Tooltip("A slap further than this from the player's head is ignored, in metres.")]
        [SerializeField] float maxHandReach = 2f;
        [SerializeField] int maxTapsPerSecond = 20;

        readonly NetworkVariable<byte> colorIndex = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        readonly NetworkVariable<bool> isMonster = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static MaterialPropertyBlock block;

        ArmLocomotion rig;
        PlayerCatch rigCatch;
        Renderer[] rigTinted;
        float showAt, caughtUntil, tapWindow, partsBackAt;
        int tapsInWindow;
        bool shown = true;
        readonly List<Renderer> hiddenParts = new List<Renderer>();

        public int ColorIndex => colorIndex.Value;
        public string ColorName => ColorNames[Mathf.Clamp(colorIndex.Value, 0, ColorNames.Length - 1)];
        public Color FurColor => ColorOf(colorIndex.Value);
        public Transform Head => head;
        public Transform LeftHand => leftHand;
        public Transform RightHand => rightHand;
        /// <summary>True while this player is playing as the monster.</summary>
        public bool IsMonster => isMonster.Value;
        public static Color ColorOf(int index) => Palette[Mathf.Clamp(index, 0, Palette.Length - 1)];

        // ------------------------------------------------------------------ the monster's view of this player (server)

        public bool IsCatchable => IsSpawned && !isMonster.Value && Time.time >= caughtUntil && !SafeZone.Contains(head.position) && !(IsOwner && ModFlags.GodMode);
        public ulong TargetId => OwnerClientId;

        public void Catch(System.Action whileDark)
        {
            if (!IsServer) return;
            caughtUntil = Time.time + 4.5f;   // longer than their fade, so it doesn't catch them again on the way out
            CaughtRpc(RpcTarget.Single(OwnerClientId, RpcTargetUse.Temp));
        }

        /// <summary>Server: makes this player the monster (their body disappears), or not.</summary>
        public void SetMonster(bool on)
        {
            if (IsServer) isMonster.Value = on;
        }

        // ------------------------------------------------------------------ lifetime

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            All.Clear();
            Local = null;
            Joined = Left = null;
            HandHeard = null;
        }

        public override void OnNetworkSpawn()
        {
            if (!All.Contains(this)) All.Add(this);
            if (IsServer) colorIndex.Value = (byte)FreeColor();
            colorIndex.OnValueChanged += OnColorChanged;
            isMonster.OnValueChanged += OnMonsterChanged;
            Show(false);
            if (IsOwner)
            {
                Local = this;
                rig = FindAnyObjectByType<ArmLocomotion>();
                if (rig != null)
                {
                    rigCatch = rig.GetComponent<PlayerCatch>();
                    rig.HandPlanted += OnOwnHand;
                    rigTinted = FurRenderers(rig.transform);
                    CopyRig();
                }
            }
            else showAt = Time.time + 0.3f;   // once its first poses have arrived
            ApplyColor();
            Joined?.Invoke(this);
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);
            colorIndex.OnValueChanged -= OnColorChanged;
            isMonster.OnValueChanged -= OnMonsterChanged;
            RestoreParts();
            if (IsOwner)
            {
                if (rig != null) rig.HandPlanted -= OnOwnHand;
                Tint(rigTinted, null);   // your hands go back to their own colour
                if (Local == this) Local = null;
            }
            Left?.Invoke(this);
        }

        public override void OnDestroy()
        {
            All.Remove(this);
            if (Local == this) Local = null;
            base.OnDestroy();
        }

        void LateUpdate()
        {
            if (!IsSpawned) return;
            if (IsOwner) CopyRig();
            else
            {
                bool want = !isMonster.Value && Time.time >= showAt;
                if (want != shown) Show(want);
            }
            if (hiddenParts.Count > 0 && Time.time >= partsBackAt) RestoreParts();
        }

        void OnMonsterChanged(bool previous, bool current)
        {
            if (!IsOwner) Show(!current && Time.time >= showAt);
        }

        void Show(bool visible)
        {
            shown = visible;
            if (visuals == null) return;
            foreach (var v in visuals) if (v != null) v.SetActive(visible);
        }

        void CopyRig()
        {
            if (rig == null) return;
            head.SetPositionAndRotation(rig.Head.position, rig.Head.rotation);
            if (rig.LeftHand != null) leftHand.SetPositionAndRotation(rig.LeftHand.position, rig.LeftHand.rotation);
            if (rig.RightHand != null) rightHand.SetPositionAndRotation(rig.RightHand.position, rig.RightHand.rotation);
        }

        // ------------------------------------------------------------------ parts (for the gore)

        /// <summary>The renderers that make up one tearable part of this player's body.</summary>
        public Renderer[] PartRenderers(BodyPart part)
        {
            switch (part)
            {
                case BodyPart.Head: return headParts;
                case BodyPart.LeftArm: return leftArmParts;
                case BodyPart.RightArm: return rightArmParts;
                default: return bodyParts;
            }
        }

        /// <summary>Where a part tears away from the rest: the neck, a shoulder, or the base of the neck for the body.</summary>
        public Vector3 TearPoint(BodyPart part)
        {
            switch (part)
            {
                case BodyPart.Head: return head.position + Vector3.down * 0.09f;
                case BodyPart.LeftArm: return leftArmParts != null && leftArmParts.Length > 0 ? leftArmParts[0].transform.position : head.position;
                case BodyPart.RightArm: return rightArmParts != null && rightArmParts.Length > 0 ? rightArmParts[0].transform.position : head.position;
                default: return head.position + Vector3.down * 0.14f;
            }
        }

        /// <summary>Where a part is now, roughly (for picking which part a claw is on).</summary>
        public Vector3 PartCenter(BodyPart part)
        {
            switch (part)
            {
                case BodyPart.Head: return head.position;
                case BodyPart.LeftArm: return Vector3.Lerp(TearPoint(part), leftHand.position, 0.5f);
                case BodyPart.RightArm: return Vector3.Lerp(TearPoint(part), rightHand.position, 0.5f);
                default: return head.position + Vector3.down * 0.42f;
            }
        }

        /// <summary>Hides a part for a while (it has been torn off; the player gets it back when they wake up).</summary>
        public void HidePart(BodyPart part, float seconds)
        {
            foreach (var r in PartRenderers(part))
            {
                if (r == null || !r.enabled) continue;
                r.enabled = false;
                hiddenParts.Add(r);
            }
            partsBackAt = Mathf.Max(partsBackAt, Time.time + seconds);
        }

        void RestoreParts()
        {
            foreach (var r in hiddenParts) if (r != null) r.enabled = true;
            hiddenParts.Clear();
        }

        // ------------------------------------------------------------------ fur colour

        int FreeColor()
        {
            for (int c = 0; c < ColorCount; c++)
            {
                bool taken = false;
                foreach (var p in All)
                    if (p != this && p.IsSpawned && p.colorIndex.Value == c) { taken = true; break; }
                if (!taken) return c;
            }
            return (int)(OwnerClientId % ColorCount);
        }

        void OnColorChanged(byte previous, byte current) => ApplyColor();

        void ApplyColor()
        {
            Color c = ColorOf(colorIndex.Value);
            Tint(tinted, c);
            if (IsOwner) Tint(rigTinted, c);
        }

        Renderer[] FurRenderers(Transform root)
        {
            var found = new List<Renderer>();
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                if (System.Array.IndexOf(r.sharedMaterials, fur) >= 0) found.Add(r);
            return found.ToArray();
        }

        // Tints the fur on these renderers (null colour puts it back).
        void Tint(Renderer[] renderers, Color? color)
        {
            if (renderers == null) return;
            block ??= new MaterialPropertyBlock();
            foreach (var r in renderers)
            {
                if (r == null) continue;
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] != fur) continue;
                    if (color.HasValue)
                    {
                        r.GetPropertyBlock(block, i);
                        block.SetColor(BaseColorId, color.Value);
                        r.SetPropertyBlock(block, i);
                    }
                    else r.SetPropertyBlock(null, i);
                }
            }
        }

        // ------------------------------------------------------------------ hand slaps

        void OnOwnHand(bool isLeft, Vector3 point, float speed)
        {
            if (IsSpawned && IsOwner && !isMonster.Value) TapRpc(isLeft, point, speed);
        }

        // Everyone else hears it from this player's hand; the server also lets the monster hear it.
        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        void TapRpc(bool isLeft, Vector3 point, float speed)
        {
            speed = Mathf.Clamp(speed, 0f, 12f);
            var source = isLeft ? leftTapSource : rightTapSource;
            if (source != null && taps != null && taps.Length > 0)
            {
                float hard = Mathf.Clamp01(speed / fullVolumeSpeed);
                source.pitch = Random.Range(0.92f, 1.08f) * Mathf.Lerp(1.15f, 0.85f, hard);
                source.PlayOneShot(taps[Random.Range(0, taps.Length)], Mathf.Lerp(0.15f, 1f, hard));
            }
            if (!IsServer) return;
            if ((point - head.position).sqrMagnitude > maxHandReach * maxHandReach) return;   // not where their hands could be
            if (Time.time - tapWindow > 1f) { tapWindow = Time.time; tapsInWindow = 0; }
            if (++tapsInWindow > maxTapsPerSecond) return;
            HandHeard?.Invoke(this, point, speed);
        }

        // ------------------------------------------------------------------ being caught

        // Sent by the server to the one player who was caught: their own machine fades and puts them back at the start.
        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        void CaughtRpc(RpcParams rpcParams = default)
        {
            if (IsOwner && rigCatch != null) rigCatch.Catch();
        }
    }
}
