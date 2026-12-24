using Unity.Netcode;
using UnityEngine;

namespace Breakthrough
{
    /// <summary>Someone the shapeshifter can hunt: you when playing solo, or any player in an online room.</summary>
    public interface IHuntTarget
    {
        /// <summary>Their head (eyes), which the monster looks at, chases and grabs for.</summary>
        Transform Head { get; }
        /// <summary>False while they're already caught and waking up at the start, or safe in the lobby.</summary>
        bool IsCatchable { get; }
        /// <summary>Their client id in an online room.</summary>
        ulong TargetId { get; }
        /// <summary>Catches them. whileDark runs once their view is black and they're back at the start (solo only).</summary>
        void Catch(System.Action whileDark);
    }

    /// <summary>The player on this machine, when playing solo.</summary>
    public sealed class LocalHuntTarget : IHuntTarget
    {
        readonly ArmLocomotion player;
        readonly PlayerCatch catcher;

        public LocalHuntTarget(ArmLocomotion player, PlayerCatch catcher)
        {
            this.player = player;
            this.catcher = catcher;
        }

        public Transform Head => player.Head;
        public bool IsCatchable => (catcher == null || !catcher.IsCaught) && !SafeZone.Contains(player.Head.position) && !ModFlags.GodMode;
        public ulong TargetId => ShapeshifterHunter.NoTarget;

        public void Catch(System.Action whileDark)
        {
            if (catcher != null) catcher.Catch(whileDark);
            else whileDark?.Invoke();
        }
    }

    /// <summary>Whether this machine is in an online room, and whether it is the one in charge of the monster.</summary>
    public static class NetState
    {
        /// <summary>True while hosting or joined (or joining) an online room.</summary>
        public static bool Online
        {
            get { var nm = NetworkManager.Singleton; return nm != null && nm.IsListening; }
        }

        /// <summary>True when playing solo, or when hosting a room: this machine decides what the monster does.</summary>
        public static bool HasAuthority
        {
            get { var nm = NetworkManager.Singleton; return nm == null || !nm.IsListening || nm.IsServer; }
        }
    }
}
