using UnityEngine;

namespace Breakthrough
{
    /// <summary>
    /// Animates the shapeshifter's skeleton in code. It walks on its arms the way the player does: each hand plants
    /// on the floor and stays there while the legless body swings past, then lifts and reaches forward again.
    /// Its head turns to stare at whatever it's after, with sudden twitches when it's agitated, and it can lunge.
    /// The bones must start unrotated (the sculpted pose), as in the Shapeshifter Rig prefab.
    /// </summary>
    [DisallowMultipleComponent]
    public class ShapeshifterBody : MonoBehaviour
    {
        [Header("Bones")]
        [SerializeField] Transform hips;
        [SerializeField] Transform chest, neck, head, bud;
        [SerializeField] Transform rightUpperArm, rightForearm, rightHand;
        [SerializeField] Transform leftUpperArm, leftForearm, leftHand;

        [Header("Where the hands touch the floor at rest (relative to this object)")]
        [SerializeField] Vector3 rightPlant = new Vector3(0.47f, 0f, 0.43f);
        [SerializeField] Vector3 leftPlant = new Vector3(-0.45f, 0f, 0.32f);

        [Header("Walking on its hands")]
        [SerializeField] float strideLength = 0.8f;
        [Tooltip("Longest time one hand takes to swing forward, in seconds. It's quicker when moving fast.")]
        [SerializeField] float stepTime = 0.32f;
        [SerializeField] float stepHeight = 0.18f;
        [SerializeField] float bodyBob = 0.07f;
        [Tooltip("Degrees it leans forward for each metre per second of speed.")]
        [SerializeField] float leanPerSpeed = 8f;
        [SerializeField] LayerMask groundLayers = Physics.DefaultRaycastLayers;

        [Header("Looking")]
        [Tooltip("What it stares at. Leave empty to look where it's going.")]
        public Transform lookTarget;
        [SerializeField] float maxHeadYaw = 85f;
        [SerializeField] float maxHeadPitch = 50f;
        [Tooltip("How twitchy it is, from 0 (calm) to 1 (frantic).")]
        [Range(0f, 1f)] public float agitation;

        /// <summary>Raised when one of its hands slaps down on the floor: (is left hand, point).</summary>
        public event System.Action<bool, Vector3> HandSlapped;

        /// <summary>When true, its hands reach for leftHandTarget and rightHandTarget instead of walking (a player in a headset is the monster).</summary>
        [System.NonSerialized] public bool handsDriven;
        [System.NonSerialized] public Vector3 leftHandTarget, rightHandTarget;

        public float Speed => speed;
        public Transform HeadBone => head;

        sealed class Arm
        {
            public bool isLeft;
            public Transform upper, fore, hand;
            public Vector3 plantLocal, wristFromPlant, bindNormal, bindPole;
            public float upperLength, foreLength;
            public Quaternion upperBindFrame, foreBindFrame;
            public Vector3 planted, touch, stepFrom, stepTo;
            public float plantedYaw, touchYaw, stepFromYaw, stepT;
            public bool stepping;
        }

        readonly Arm right = new Arm(), left = new Arm { isLeft = true };
        Transform[] allBones;
        Vector3[] bindPositions;
        Quaternion[] bindRotations;
        Vector3 hipsBind, lastPosition, flatVelocity;
        float speed, forwardAccel, lean, roll, sway, lookYaw, lookPitch, tilt;
        float twitchTimer, twitchAge, twitchYaw, twitchPitch, twitchRoll, budPhase;
        float lungeAge = 99f, lungeTime = 0.45f;
        Vector3 lungeTarget;
        bool ready, resting;
        Shapeshifter owner;

        void Awake()
        {
            owner = GetComponentInParent<Shapeshifter>();
            allBones = new[] { hips, chest, neck, head, bud, rightUpperArm, rightForearm, rightHand, leftUpperArm, leftForearm, leftHand };
            bindPositions = new Vector3[allBones.Length];
            bindRotations = new Quaternion[allBones.Length];
            for (int i = 0; i < allBones.Length; i++)
            {
                if (allBones[i] == null) continue;
                bindPositions[i] = allBones[i].localPosition;
                bindRotations[i] = allBones[i].localRotation;
            }
            hipsBind = hips.localPosition;
            SetUpArm(right, rightUpperArm, rightForearm, rightHand, rightPlant);
            SetUpArm(left, leftUpperArm, leftForearm, leftHand, leftPlant);
        }

        // Bind measurements, in this object's space (the bones start unrotated).
        void SetUpArm(Arm a, Transform upper, Transform fore, Transform hand, Vector3 plant)
        {
            a.upper = upper; a.fore = fore; a.hand = hand; a.plantLocal = plant;
            Vector3 s = transform.InverseTransformPoint(upper.position);
            Vector3 e = transform.InverseTransformPoint(fore.position);
            Vector3 w = transform.InverseTransformPoint(hand.position);
            a.upperLength = (e - s).magnitude;
            a.foreLength = (w - e).magnitude;
            a.wristFromPlant = w - plant;
            a.bindNormal = Vector3.Cross(e - s, w - e).normalized;
            a.upperBindFrame = Quaternion.LookRotation(e - s, a.bindNormal);
            a.foreBindFrame = Quaternion.LookRotation(w - e, a.bindNormal);
            Vector3 along = s + Vector3.Project(e - s, w - s);
            a.bindPole = (e - along).normalized;
        }

        void OnEnable()
        {
            ready = false;
        }

        /// <summary>Throws itself at a point: body forward, both hands reaching for it.</summary>
        public void Lunge(Vector3 target, float duration = 0.45f)
        {
            lungeTarget = target;
            lungeTime = Mathf.Max(0.1f, duration);
            lungeAge = 0f;
        }

        void LateUpdate()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            // While it is changing shape the form is squashed and spun, so hold the sculpted pose.
            if (owner != null && owner.IsShifting) { Rest(); ready = false; return; }
            resting = false;

            if (!ready || (transform.position - lastPosition).sqrMagnitude > 2.25f) ResetGait();
            Vector3 v = (transform.position - lastPosition) / dt;
            v.y = 0f;
            lastPosition = transform.position;
            Vector3 previous = flatVelocity;
            flatVelocity = Vector3.Lerp(flatVelocity, v, 1f - Mathf.Exp(-10f * dt));
            speed = flatVelocity.magnitude;
            forwardAccel = Mathf.Lerp(forwardAccel, Vector3.Dot(flatVelocity - previous, transform.forward) / dt, 1f - Mathf.Exp(-6f * dt));

            lungeAge += dt;
            float lunge = lungeAge < lungeTime ? Mathf.Sin(lungeAge / lungeTime * Mathf.PI) : 0f;

            if (!handsDriven)
            {
                Step(right, left, dt);
                Step(left, right, dt);
            }
            PoseBody(dt, lunge);
            PoseHead(dt, lunge);
            Reach(right, lunge);
            Reach(left, lunge);
            if (bud != null)
            {
                budPhase += dt * (3f + 9f * agitation);
                bud.localRotation = bindRotations[4] * Quaternion.Euler(Mathf.Sin(budPhase * 1.7f) * 12f * (0.3f + agitation), Mathf.Sin(budPhase) * 18f * (0.3f + agitation), 0f);
            }
        }

        void ResetGait()
        {
            lastPosition = transform.position;
            flatVelocity = Vector3.zero;
            foreach (var a in new[] { right, left })
            {
                a.planted = a.touch = Ground(transform.TransformPoint(a.plantLocal));
                a.plantedYaw = a.touchYaw = transform.eulerAngles.y;
                a.stepping = false;
            }
            ready = true;
        }

        void Rest()
        {
            if (resting) return;
            for (int i = 0; i < allBones.Length; i++)
            {
                if (allBones[i] == null) continue;
                allBones[i].localPosition = bindPositions[i];
                allBones[i].localRotation = bindRotations[i];
            }
            resting = true;
        }

        // ------------------------------------------------------------------ hands on the floor

        void Step(Arm a, Arm other, float dt)
        {
            float bodyYaw = transform.eulerAngles.y;
            float stepDuration = Mathf.Clamp(0.55f * strideLength / Mathf.Max(speed, 0.01f), 0.16f, stepTime);
            Vector3 home = transform.TransformPoint(a.plantLocal) + flatVelocity * (stepDuration * 0.6f);
            if (a.stepping)
            {
                a.stepT += dt / stepDuration;
                float t = Mathf.Clamp01(a.stepT);
                float s = t * t * (3f - 2f * t);
                a.touch = Vector3.Lerp(a.stepFrom, a.stepTo, s) + Vector3.up * (Mathf.Sin(t * Mathf.PI) * stepHeight);
                a.touchYaw = Mathf.LerpAngle(a.stepFromYaw, bodyYaw, s);
                if (t >= 1f)
                {
                    a.stepping = false;
                    a.planted = a.touch = a.stepTo;
                    a.plantedYaw = a.touchYaw = bodyYaw;
                    HandSlapped?.Invoke(a.isLeft, a.planted);
                }
                return;
            }
            a.touch = a.planted;
            a.touchYaw = a.plantedYaw;
            Vector3 off = a.planted - home;
            off.y = 0f;
            bool moving = speed > 0.15f;
            float turned = Mathf.Abs(Mathf.DeltaAngle(a.plantedYaw, bodyYaw));
            bool due = off.magnitude > (moving ? strideLength * 0.5f : 0.12f) || turned > 50f;
            if (off.magnitude > strideLength * 2f) { a.planted = a.touch = Ground(home); a.plantedYaw = bodyYaw; return; }   // fell far behind
            if (!due || other.stepping) return;
            a.stepping = true;
            a.stepT = 0f;
            a.stepFrom = a.planted;
            a.stepFromYaw = a.plantedYaw;
            Vector3 ahead = moving ? flatVelocity.normalized * strideLength * 0.35f : Vector3.zero;
            a.stepTo = Ground(home + ahead);
        }

        Vector3 Ground(Vector3 point)
        {
            Vector3 from = new Vector3(point.x, transform.position.y + 0.8f, point.z);
            if (Physics.Raycast(from, Vector3.down, out RaycastHit hit, 1.8f, groundLayers, QueryTriggerInteraction.Ignore)) return hit.point;
            return new Vector3(point.x, transform.position.y, point.z);
        }

        // ------------------------------------------------------------------ body and head

        void PoseBody(float dt, float lunge)
        {
            float moving = Mathf.Clamp01(speed / 1.5f);
            float bob = 0f;
            if (right.stepping) bob += Mathf.Sin(Mathf.Clamp01(right.stepT) * Mathf.PI);
            if (left.stepping) bob += Mathf.Sin(Mathf.Clamp01(left.stepT) * Mathf.PI);
            bob *= bodyBob * moving;
            lean = Mathf.Lerp(lean, Mathf.Min(speed * leanPerSpeed, 28f) + lunge * 32f, 1f - Mathf.Exp(-6f * dt));
            float targetRoll = ((right.stepping ? 7f : 0f) - (left.stepping ? 7f : 0f)) * moving;   // leans onto the hand that's down
            roll = Mathf.Lerp(roll, targetRoll, 1f - Mathf.Exp(-8f * dt));
            sway = Mathf.Lerp(sway, Mathf.Clamp(-forwardAccel * 4f, -14f, 14f), 1f - Mathf.Exp(-5f * dt));   // the legless stump swings
            float breathe = Mathf.Sin(Time.time * Mathf.Lerp(1.3f, 3.2f, agitation) * Mathf.PI * 2f) * Mathf.Lerp(1.5f, 3f, agitation);

            hips.localPosition = hipsBind + Vector3.up * bob;
            hips.localRotation = bindRotations[0] * Quaternion.Euler(lean * 0.35f + sway, 0f, roll * 0.5f);
            chest.localRotation = bindRotations[1] * Quaternion.Euler(lean * 0.65f + breathe, 0f, roll * 0.5f);
        }

        void PoseHead(float dt, float lunge)
        {
            Vector3 dir = lookTarget != null ? lookTarget.position - head.position : transform.forward;
            if (lunge > 0f) dir = lungeTarget - head.position;
            Vector3 local = Quaternion.Inverse(chest.rotation) * dir;
            float yaw = Mathf.Clamp(Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg, -maxHeadYaw, maxHeadYaw);
            float pitch = Mathf.Clamp(-Mathf.Atan2(local.y, new Vector2(local.x, local.z).magnitude) * Mathf.Rad2Deg, -maxHeadPitch, maxHeadPitch);
            float follow = 1f - Mathf.Exp(-(3f + 9f * agitation) * dt);
            lookYaw = Mathf.LerpAngle(lookYaw, yaw, follow);
            lookPitch = Mathf.LerpAngle(lookPitch, pitch, follow);
            tilt = Mathf.Lerp(tilt, lookTarget != null ? 14f : 0f, 1f - Mathf.Exp(-2f * dt));   // a curious, wrong head tilt while staring

            // Twitches snap the head round, then it eases back.
            twitchTimer -= dt;
            twitchAge += dt;
            if (twitchTimer <= 0f)
            {
                twitchTimer = Random.Range(0.4f, 2.2f) / Mathf.Lerp(0.3f, 1.5f, agitation);
                bool big = Random.value < agitation * 0.6f;
                twitchYaw = Random.Range(-1f, 1f) * (big ? 35f : 10f) * (0.3f + agitation);
                twitchPitch = Random.Range(-1f, 1f) * (big ? 15f : 6f);
                twitchRoll = Random.Range(-1f, 1f) * (big ? 45f : 12f);
                twitchAge = 0f;
            }
            float decay = Mathf.Exp(-twitchAge * 5f);
            neck.localRotation = bindRotations[2] * Quaternion.Euler(lookPitch * 0.35f, lookYaw * 0.4f, 0f);
            head.localRotation = bindRotations[3] * Quaternion.Euler(lookPitch * 0.65f + twitchPitch * decay, lookYaw * 0.6f + twitchYaw * decay, tilt + twitchRoll * decay);
        }

        // ------------------------------------------------------------------ arms (two-bone IK)

        void Reach(Arm a, float lunge)
        {
            Quaternion handYaw = Quaternion.Euler(0f, a.touchYaw, 0f);
            Vector3 wrist = handsDriven ? (a.isLeft ? leftHandTarget : rightHandTarget) : a.touch + handYaw * a.wristFromPlant;
            if (lunge > 0f)
            {
                Vector3 side = transform.right * (a.isLeft ? -0.22f : 0.22f);
                wrist = Vector3.Lerp(wrist, lungeTarget + side, lunge);
            }
            Vector3 shoulder = a.upper.position;
            Vector3 pole = transform.rotation * a.bindPole;
            Vector3 elbow = Elbow(shoulder, ref wrist, pole, a.upperLength, a.foreLength);
            Vector3 n = Vector3.Cross(elbow - shoulder, wrist - elbow);
            n = n.sqrMagnitude < 1e-8f ? transform.rotation * a.bindNormal : n.normalized;
            a.upper.rotation = Quaternion.LookRotation(elbow - shoulder, n) * Quaternion.Inverse(a.upperBindFrame);
            a.fore.rotation = Quaternion.LookRotation(wrist - elbow, n) * Quaternion.Inverse(a.foreBindFrame);
            a.hand.rotation = handsDriven ? a.fore.rotation : lunge > 0f ? Quaternion.Slerp(handYaw, a.fore.rotation, lunge) : handYaw;
        }

        static Vector3 Elbow(Vector3 shoulder, ref Vector3 wrist, Vector3 pole, float upper, float fore)
        {
            Vector3 d = wrist - shoulder;
            float length = d.magnitude;
            Vector3 dir = length > 1e-4f ? d / length : Vector3.down;
            float max = (upper + fore) * 0.999f, min = Mathf.Abs(upper - fore) + 0.01f;
            if (length > max || length < min)
            {
                length = Mathf.Clamp(length, min, max);
                wrist = shoulder + dir * length;   // out of reach: the arm stretches as far as it can
            }
            float along = (upper * upper - fore * fore + length * length) / (2f * length);
            float outward = Mathf.Sqrt(Mathf.Max(0f, upper * upper - along * along));
            Vector3 bend = Vector3.ProjectOnPlane(pole, dir);
            if (bend.sqrMagnitude < 1e-6f) bend = Vector3.ProjectOnPlane(Vector3.down, dir);
            return shoulder + dir * along + bend.normalized * outward;
        }
    }
}
