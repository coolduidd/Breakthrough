using System.Collections.Generic;
using UnityEngine;

namespace Breakthrough
{
    /// <summary>
    /// A place the monster can't get you, like the lobby at the top of the stairs. Anyone whose head is inside this
    /// box can't be seen, heard, chased or caught by the shapeshifter, and a player who is the monster can't come in.
    /// </summary>
    [DisallowMultipleComponent]
    public class SafeZone : MonoBehaviour
    {
        [Tooltip("Middle of the safe box, in this object's space.")]
        [SerializeField] Vector3 center;
        [SerializeField] Vector3 size = new Vector3(9f, 3f, 8f);

        static readonly List<SafeZone> zones = new List<SafeZone>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => zones.Clear();

        void OnEnable() { if (!zones.Contains(this)) zones.Add(this); }
        void OnDisable() => zones.Remove(this);

        /// <summary>True if this point is inside any safe zone.</summary>
        public static bool Contains(Vector3 point)
        {
            foreach (var z in zones)
                if (z != null && z.Inside(point, 0f)) return true;
            return false;
        }

        /// <summary>True if a sphere of this radius at this point overlaps any safe zone.</summary>
        public static bool Overlaps(Vector3 point, float radius)
        {
            foreach (var z in zones)
                if (z != null && z.Inside(point, radius)) return true;
            return false;
        }

        /// <summary>The nearest point outside every safe zone, at least margin metres clear of them.</summary>
        public static Vector3 PushOut(Vector3 point, float margin)
        {
            foreach (var z in zones)
            {
                if (z == null || !z.Inside(point, margin)) continue;
                Vector3 local = z.transform.InverseTransformPoint(point) - z.center;
                Vector3 half = z.size * 0.5f + Vector3.one * margin;
                // Out through the nearest side, ignoring up and down.
                float toX = half.x - Mathf.Abs(local.x), toZ = half.z - Mathf.Abs(local.z);
                if (toX < toZ) local.x = Mathf.Sign(local.x) * (half.x + 0.001f);
                else local.z = Mathf.Sign(local.z) * (half.z + 0.001f);
                point = z.transform.TransformPoint(local + z.center);
            }
            return point;
        }

        bool Inside(Vector3 point, float margin)
        {
            Vector3 local = transform.InverseTransformPoint(point) - center;
            Vector3 half = size * 0.5f + Vector3.one * margin;
            return Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.y) <= half.y && Mathf.Abs(local.z) <= half.z;
        }

        void OnDrawGizmos()
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(0.2f, 1f, 0.35f, 0.08f);
            Gizmos.DrawCube(center, size);
            Gizmos.color = new Color(0.2f, 1f, 0.35f, 0.7f);
            Gizmos.DrawWireCube(center, size);
        }
    }
}
