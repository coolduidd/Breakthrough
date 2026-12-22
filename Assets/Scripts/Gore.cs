using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Breakthrough
{
    /// <summary>The parts a player can lose to the monster.</summary>
    public enum BodyPart : byte { Head, LeftArm, RightArm, Body }

    /// <summary>
    /// Blood and torn-off body parts, for when a player who is the monster rips into someone. It is all cosmetic and
    /// plays on each machine by itself: the host decides who lost what, and every machine shows it. Torn parts fall
    /// and tumble, fresh stumps spurt, and blood bursts out and splashes the floor and walls.
    /// </summary>
    [DisallowMultipleComponent]
    public class Gore : MonoBehaviour
    {
        public static Gore Instance { get; private set; }

        [Header("Templates (kept switched off)")]
        [Tooltip("A burst of blood as a part tears away.")]
        [SerializeField] ParticleSystem burst;
        [Tooltip("Pulsing jets from a fresh stump.")]
        [SerializeField] ParticleSystem spurt;

        [Header("Stumps and splatter")]
        [Tooltip("Torn flesh round a bone end, facing +Z, modelled 1 unit across.")]
        [SerializeField] Mesh stump;
        [SerializeField] Material[] stumpMaterials;
        [Tooltip("An alpha-clipped material whose texture holds 2 x 2 splats.")]
        [SerializeField] Material splatMaterial;
        [SerializeField] int maxSplats = 90;
        [SerializeField] int maxPieces = 16;
        [Tooltip("Seconds a torn-off part lies there before it goes.")]
        [SerializeField] float pieceLifetime = 30f;
        [Tooltip("Seconds until the victim wakes up whole again (after their fade).")]
        [SerializeField] float missingFor = 3.6f;

        [Header("Sounds")]
        [SerializeField] AudioClip rip;
        [SerializeField] AudioClip splash;

        const int Debris = 2;   // Ignore Raycast: nothing aims at it, climbs it or sees through it
        readonly Queue<GameObject> splats = new Queue<GameObject>(), pieces = new Queue<GameObject>();
        Mesh[] splatMeshes;
        MaterialPropertyBlock block;

        void Awake()
        {
            Instance = this;
            block = new MaterialPropertyBlock();
            splatMeshes = new Mesh[4];
            for (int i = 0; i < 4; i++) splatMeshes[i] = SplatQuad(i % 2, i / 2);
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (splatMeshes != null) foreach (var m in splatMeshes) if (m != null) Destroy(m);
        }

        // ------------------------------------------------------------------ someone else loses a part

        /// <summary>Tears a part off another player's body (as seen by everyone but them).</summary>
        public void RipAvatar(NetworkPlayer victim, BodyPart part, Vector3 pull)
        {
            if (victim == null) return;
            Vector3 tear = victim.TearPoint(part);
            Vector3 away = Away(pull, victim.PartCenter(part) - tear);
            float radius = part == BodyPart.Head || part == BodyPart.Body ? 0.075f : 0.048f;
            Detach(victim.PartRenderers(part), tear, away, radius);
            victim.HidePart(part, missingFor);

            // The raw end left on the body, spurting.
            var rest = part == BodyPart.Body ? victim.Head : (victim.PartRenderers(BodyPart.Body) is Renderer[] b && b.Length > 0 && b[0] != null ? b[0].transform : victim.Head);
            var end = AddStump(rest, tear, -away, radius);
            Destroy(end.gameObject, missingFor);
            Play(spurt, rest, tear, -away + Vector3.up * 0.4f, missingFor);
            Wound(tear, away, part == BodyPart.Head ? 1.3f : 1f);
        }

        // ------------------------------------------------------------------ you lose a part

        /// <summary>Your own arm comes off in front of you (or blood fills your view), just before you black out.</summary>
        public void RipLocal(BodyPart part, Vector3 pull)
        {
            var rig = FindAnyObjectByType<ArmLocomotion>();
            if (rig == null) return;
            var eye = rig.Head;
            if (part == BodyPart.LeftArm || part == BodyPart.RightArm)
            {
                bool left = part == BodyPart.LeftArm;
                var hand = left ? rig.LeftHand : rig.RightHand;
                var upper = rig.transform.Find(left ? "Arms/Left Upper Arm" : "Arms/Right Upper Arm");
                var fore = rig.transform.Find(left ? "Arms/Left Forearm" : "Arms/Right Forearm");
                var parts = new List<Renderer>();
                foreach (var t in new[] { hand, upper, fore })
                    if (t != null && t.TryGetComponent(out Renderer r) && r.enabled) parts.Add(r);
                Vector3 tear = upper != null ? upper.position : eye.position + Vector3.down * 0.25f;
                Vector3 away = Away(pull, (hand != null ? hand.position : tear + eye.forward) - tear);
                Detach(parts.ToArray(), tear, away, 0.048f);
                foreach (var r in parts) r.enabled = false;
                StartCoroutine(After(missingFor, () => { foreach (var r in parts) if (r != null) r.enabled = true; }));
                if (upper != null) Play(spurt, upper, tear, -away + Vector3.up * 0.3f, missingFor);
                Wound(tear, away, 1f);
            }
            else
            {
                // Head or body: the burst comes straight at your eyes.
                Vector3 at = eye.position + eye.forward * 0.3f + Vector3.down * (part == BodyPart.Body ? 0.25f : 0.05f);
                Play(burst, null, at, -eye.forward + Random.insideUnitSphere * 0.3f, 0.5f);
                Wound(at, eye.forward, 1.2f);
            }
        }

        // ------------------------------------------------------------------ pieces

        // A tumbling copy of these renderers, with a raw, bleeding end where it tore away.
        void Detach(Renderer[] parts, Vector3 tear, Vector3 away, float radius)
        {
            if (parts == null) return;
            var root = new GameObject("Torn Part") { layer = Debris };
            root.transform.position = tear;
            var bounds = new Bounds(tear, Vector3.one * 0.05f);
            int copies = 0;
            foreach (var r in parts)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || !r.TryGetComponent(out MeshFilter mf)) continue;
                var copy = new GameObject(r.name) { layer = Debris };
                copy.transform.SetParent(root.transform, false);
                copy.transform.SetPositionAndRotation(r.transform.position, r.transform.rotation);
                copy.transform.localScale = r.transform.lossyScale;
                copy.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                var mr = copy.AddComponent<MeshRenderer>();
                mr.sharedMaterials = r.sharedMaterials;
                for (int i = 0; i < r.sharedMaterials.Length; i++)
                {
                    r.GetPropertyBlock(block, i);
                    mr.SetPropertyBlock(block, i);
                }
                bounds.Encapsulate(r.bounds);
                copies++;
            }
            if (copies == 0) { Destroy(root); return; }
            var box = root.AddComponent<BoxCollider>();
            box.center = bounds.center - tear;
            box.size = Vector3.Max(bounds.size * 0.75f, Vector3.one * 0.06f);
            var body = root.AddComponent<Rigidbody>();
            body.mass = 2f;
            body.linearDamping = 0.15f;
            body.angularDamping = 0.4f;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            body.linearVelocity = away * Random.Range(2.2f, 3.6f) + Vector3.up * Random.Range(1.2f, 2.2f);
            body.angularVelocity = Random.insideUnitSphere * 9f;
            AddStump(root.transform, tear, -away, radius);
            Play(spurt, root.transform, tear, -away, 2.2f);
            pieces.Enqueue(root);
            while (pieces.Count > maxPieces) { var old = pieces.Dequeue(); if (old != null) Destroy(old); }
            StartCoroutine(Expire(root, pieceLifetime));
        }

        Transform AddStump(Transform parent, Vector3 at, Vector3 facing, float radius)
        {
            var go = new GameObject("Stump") { layer = Debris };
            go.transform.SetParent(parent, true);
            go.transform.SetPositionAndRotation(at, Quaternion.LookRotation(facing.sqrMagnitude > 1e-6f ? facing : Vector3.up, Random.onUnitSphere));
            go.transform.localScale = Vector3.one * radius * (parent != null ? 1f / Mathf.Max(0.001f, parent.lossyScale.x) : 1f);
            if (stump != null)
            {
                go.AddComponent<MeshFilter>().sharedMesh = stump;
                go.AddComponent<MeshRenderer>().sharedMaterials = stumpMaterials;
            }
            return go.transform;
        }

        IEnumerator Expire(GameObject piece, float after)
        {
            yield return new WaitForSeconds(Mathf.Max(0f, after - 1f));
            if (piece == null) yield break;
            Vector3 start = piece.transform.localScale;
            for (float t = 0f; t < 1f && piece != null; t += Time.deltaTime)
            {
                piece.transform.localScale = start * (1f - t);
                yield return null;
            }
            if (piece != null) Destroy(piece);
        }

        // ------------------------------------------------------------------ blood

        // The burst, the sounds and the splatter where a part tore away.
        void Wound(Vector3 at, Vector3 away, float amount)
        {
            Play(burst, null, at, away + Vector3.up * 0.5f, 0.4f);
            if (rip != null) AudioSource.PlayClipAtPoint(rip, at, 1f);
            if (splash != null) StartCoroutine(After(0.22f, () => AudioSource.PlayClipAtPoint(splash, at, 0.9f)));
            int count = Mathf.RoundToInt(12 * amount);
            for (int i = 0; i < count; i++)
            {
                Vector3 d = (away * 0.8f + Random.insideUnitSphere * 0.9f + Vector3.down * 0.7f).normalized;
                if (Physics.Raycast(at, d, out RaycastHit hit, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    Splat(hit.point, hit.normal, Random.Range(0.1f, 0.32f) * amount, 0f);
            }
            // A pool spreads under where they were.
            if (Physics.Raycast(at + Vector3.up * 0.1f, Vector3.down, out RaycastHit floor, 3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                Splat(floor.point, floor.normal, 0.75f * amount, 1.6f);
        }

        void Splat(Vector3 point, Vector3 normal, float size, float growSeconds)
        {
            if (splatMaterial == null) return;
            var go = new GameObject("Blood") { layer = Debris };
            go.transform.SetPositionAndRotation(point + normal * (0.002f + Random.value * 0.002f), Quaternion.LookRotation(-normal, Random.onUnitSphere) );
            go.transform.Rotate(0f, 0f, Random.Range(0f, 360f), Space.Self);
            go.AddComponent<MeshFilter>().sharedMesh = splatMeshes[Random.Range(0, splatMeshes.Length)];
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = splatMaterial;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (growSeconds > 0f) StartCoroutine(Grow(go.transform, size, growSeconds));
            else go.transform.localScale = Vector3.one * size;
            splats.Enqueue(go);
            while (splats.Count > maxSplats) { var old = splats.Dequeue(); if (old != null) Destroy(old); }
        }

        IEnumerator Grow(Transform t, float size, float seconds)
        {
            for (float k = 0f; k < seconds && t != null; k += Time.deltaTime)
            {
                float s = Mathf.Sqrt(k / seconds);
                t.localScale = Vector3.one * Mathf.Lerp(0.1f, size, s);
                yield return null;
            }
            if (t != null) t.localScale = Vector3.one * size;
        }

        void Play(ParticleSystem template, Transform parent, Vector3 at, Vector3 direction, float seconds)
        {
            if (template == null) return;
            var ps = Instantiate(template, at, Quaternion.LookRotation(direction.sqrMagnitude > 1e-6f ? direction : Vector3.up), parent);
            ps.gameObject.layer = Debris;
            ps.gameObject.SetActive(true);
            ps.Play(true);
            Destroy(ps.gameObject, seconds + ps.main.startLifetime.constantMax + 0.5f);
        }

        static Vector3 Away(Vector3 pull, Vector3 fallback)
        {
            Vector3 d = pull.sqrMagnitude > 1e-4f ? pull : fallback;
            return d.sqrMagnitude > 1e-6f ? d.normalized : Vector3.up;
        }

        IEnumerator After(float seconds, System.Action then)
        {
            yield return new WaitForSeconds(seconds);
            then();
        }

        // One cell of the 2 x 2 splat texture on a unit quad facing -Z.
        static Mesh SplatQuad(int cx, int cy)
        {
            var m = new Mesh { name = "Blood Splat " + cx + cy };
            m.vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f) };
            float u0 = cx * 0.5f, v0 = cy * 0.5f;
            m.uv = new[] { new Vector2(u0, v0), new Vector2(u0 + 0.5f, v0), new Vector2(u0 + 0.5f, v0 + 0.5f), new Vector2(u0, v0 + 0.5f) };
            m.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            m.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            m.RecalculateTangents();
            m.RecalculateBounds();
            return m;
        }
    }
}
