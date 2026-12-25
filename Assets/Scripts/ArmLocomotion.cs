using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using TrackedPoseDriver = UnityEngine.InputSystem.XR.TrackedPoseDriver;

namespace Breakthrough
{
    /// <summary>
    /// Legless arm movement for VR. Put a hand on anything (floor, wall, ceiling, a crate) and push or pull it:
    /// the hand stays where it touched and your body moves the other way. Let go mid-swing to fling yourself.
    /// You rest on the floor at a short, fixed height, so your hands reach the ground without bending over.
    ///
    /// Everything runs once per frame in step with the headset (no rigidbody), so movement is smooth at any
    /// refresh rate, jumps feel the same at 72 or 120 Hz, and your head can't be pushed into walls.
    /// Without a headset it falls back to mouse and keyboard (or gamepad) walking, for testing in the Editor.
    /// </summary>
    [DisallowMultipleComponent]
    public class ArmLocomotion : MonoBehaviour
    {
        public enum TurnMode { None, Snap, Smooth }

        [Header("Rig")]
        [Tooltip("The headset camera, moved by a Tracked Pose Driver.")]
        [SerializeField] Transform head;
        [SerializeField] Transform leftController, rightController;
        [Tooltip("The visible hands. They stay where they touch something while the controllers keep moving.")]
        [SerializeField] Transform leftHand, rightHand;
        [Tooltip("Trigger collider that travels with the body, so other things (like the monster) can detect you.")]
        [SerializeField] CapsuleCollider bodyCollider;

        [Header("Hands")]
        [Tooltip("The point each hand touches with, relative to its controller (right hand; mirrored for the left).")]
        [SerializeField] Vector3 handOffset = new Vector3(0f, 0f, 0.03f);
        [SerializeField] float handRadius = 0.06f;
        [Tooltip("Hands can't reach further than this from your head.")]
        [SerializeField] float maxArmLength = 1.2f;
        [Tooltip("A planted hand lets go once it's lifted this far off the surface.")]
        [SerializeField] float releaseDistance = 0.01f;
        [Tooltip("A planted hand also lets go when its controller gets this far from it, so you never get stuck.")]
        [SerializeField] float unstickDistance = 0.6f;

        [Header("Body")]
        [Tooltip("How high your eyes are when you rest on the floor. Lower makes the floor easier to reach.")]
        [SerializeField] float bodyHeight = 0.85f;
        [SerializeField] float bodyRadius = 0.2f;
        [SerializeField] float gravity = 9.81f;
        [Tooltip("How quickly you stop sliding once you land.")]
        [SerializeField] float groundFriction = 8f;
        [SerializeField] LayerMask collisionLayers = Physics.DefaultRaycastLayers;

        [Header("Jumping")]
        [Tooltip("Boost to your speed when you let go mid-swing.")]
        [SerializeField] float jumpMultiplier = 1.2f;
        [Tooltip("Swings slower than this, in metres per second, aren't boosted.")]
        [SerializeField] float minJumpSpeed = 0.6f;
        [SerializeField] float maxJumpSpeed = 6.5f;
        [Tooltip("Your launch speed is your average speed over this many seconds before you let go.")]
        [SerializeField] float jumpSampleTime = 0.06f;

        [Header("Turning (right thumbstick)")]
        [SerializeField] TurnMode turnMode = TurnMode.Snap;
        [SerializeField] float snapTurnAngle = 45f;
        [SerializeField] float smoothTurnSpeed = 120f;

        [Header("Feel")]
        [Tooltip("Controller buzz when a hand hits something, from 0 to 1.")]
        [SerializeField, Range(0f, 1f)] float hapticStrength = 0.4f;

        [Header("Without a headset (mouse and keyboard)")]
        [SerializeField] float desktopSpeed = 2.5f;
        [SerializeField] float desktopSprintSpeed = 4.5f;
        [SerializeField] float desktopJumpSpeed = 4.2f;
        [Tooltip("Steps up to this high are climbed automatically when walking with the keyboard.")]
        [SerializeField] float desktopStepHeight = 0.3f;
        [SerializeField] float mouseSensitivity = 0.1f;
        [SerializeField] float stickSensitivity = 160f;
        [Tooltip("How far down the camera looks at the start, in degrees.")]
        [SerializeField] float desktopStartPitch = 25f;

        [Tooltip("Tick when a simulator or another script moves the camera and controllers instead of a headset.")]
        public bool posesDrivenExternally;

        [Tooltip("A player who falls below this height is put back at the start.")]
        [SerializeField] float fallLimit = -25f;

        /// <summary>Raised when a hand lands on something: (is left hand, contact point, hand speed in m/s).</summary>
        public event System.Action<bool, Vector3, float> HandPlanted;
        /// <summary>Raised whenever a hand comes to rest on something, however gently: (is left hand, contact point, what it touched).</summary>
        public event System.Action<bool, Vector3, Collider> HandTouched;

        public bool UsingHeadset => usingHeadset;
        public bool IsGrounded => grounded;
        public bool LeftTouching => left.planted;
        public bool RightTouching => right.planted;
        /// <summary>How fast the body moved last frame, in metres per second.</summary>
        public Vector3 Velocity => frameVelocity;
        public Transform Head => head;
        /// <summary>The visible hands (they stay put on what they touch).</summary>
        public Transform LeftHand => leftHand;
        public Transform RightHand => rightHand;

        sealed class Hand
        {
            public readonly bool isLeft;
            public Transform controller, visual;
            public Vector3 position;          // where the visible hand is
            public bool planted;
            public Vector3 anchor, normal;    // where it's planted, and the surface's direction
            public Hand(bool isLeft) { this.isLeft = isLeft; }
        }

        const float Skin = 0.01f;            // gap kept between the body or hands and what they touch
        const float ContactReach = 0.004f;   // a free hand this close above a surface counts as touching it
        const float WalkableY = 0.6f;        // surfaces flatter than about 53 degrees count as ground
        const float DesktopHeadHeight = 1.6f;

        readonly Hand left = new Hand(true), right = new Hand(false);
        readonly Vector3[] moveSamples = new Vector3[64];
        readonly float[] timeSamples = new float[64];
        readonly Collider[] overlaps = new Collider[16];
        int sampleIndex;
        bool usingHeadset, modeChosen, grounded, wasPlanted, snapReady = true, recenterPending;
        Vector3 velocity, frameVelocity, lastHead, spawnHead;
        float spawnYaw, desktopPitch, recenterAt;
        TrackedPoseDriver[] poseDrivers;
        InputAction turnAction, moveAction, lookAction, jumpAction, sprintAction;

        void Awake()
        {
            left.controller = leftController; left.visual = leftHand;
            right.controller = rightController; right.visual = rightHand;
            poseDrivers = GetComponentsInChildren<TrackedPoseDriver>(true);
            spawnHead = head.position;
            spawnYaw = head.eulerAngles.y;
            lastHead = head.position;
            left.position = right.position = head.position;

            if (bodyCollider != null)
            {
                bodyCollider.isTrigger = true;
                bodyCollider.direction = 1;
                bodyCollider.radius = bodyRadius;
                bodyCollider.height = bodyHeight + bodyRadius;
                bodyCollider.center = new Vector3(0f, -(bodyHeight - bodyRadius) * 0.5f, 0f);
            }

            turnAction = new InputAction("Turn", InputActionType.Value, "<XRController>{RightHand}/{Primary2DAxis}", expectedControlType: "Vector2");
            var actions = InputSystem.actions;
            if (actions != null)
            {
                actions.FindActionMap("Player")?.Enable();
                moveAction = actions.FindAction("Player/Move");
                lookAction = actions.FindAction("Player/Look");
                jumpAction = actions.FindAction("Player/Jump");
                sprintAction = actions.FindAction("Player/Sprint");
            }
        }

        void OnEnable() => turnAction.Enable();

        void OnDisable()
        {
            turnAction.Disable();
            SetCursorLocked(false);
        }

        void OnDestroy() => turnAction.Dispose();

        void OnValidate()
        {
            bodyRadius = Mathf.Max(0.05f, bodyRadius);
            bodyHeight = Mathf.Max(bodyHeight, bodyRadius * 2f + 0.05f);
            handRadius = Mathf.Max(0.01f, handRadius);
        }

        void Update()
        {
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            if (dt <= 0f) return;

            bool headset = posesDrivenExternally || XRSettings.isDeviceActive;
            if (!modeChosen || headset != usingHeadset) SetMode(headset);

            // Turning swings the rig around your head; it isn't movement, so it's done before measuring speed.
            if (usingHeadset) { if (!posesDrivenExternally) UpdateTurning(dt); }
            else DesktopLook();

            Vector3 rootBefore = transform.position;
            if (usingHeadset) HeadsetStep(dt);
            else DesktopMove(dt);

            Vector3 moved = transform.position - rootBefore;
            frameVelocity = moved / dt;
            sampleIndex = (sampleIndex + 1) % moveSamples.Length;
            moveSamples[sampleIndex] = moved;
            timeSamples[sampleIndex] = dt;

            PlaceVisuals();
            if (head.position.y < fallLimit) Teleport(spawnHead, spawnYaw);
        }

        /// <summary>Puts your head at a spot, facing a direction, and stops all movement.</summary>
        public void Teleport(Vector3 headPosition, float yaw)
        {
            transform.RotateAround(head.position, Vector3.up, Mathf.DeltaAngle(head.eulerAngles.y, yaw));
            transform.position += headPosition - head.position;
            velocity = Vector3.zero;
            grounded = wasPlanted = false;
            lastHead = head.position;
            left.planted = right.planted = false;
            left.position = right.position = head.position;
            System.Array.Clear(timeSamples, 0, timeSamples.Length);
        }

        /// <summary>Puts you back where you started.</summary>
        public void Respawn() => Teleport(spawnHead, spawnYaw);

        /// <summary>Turns you around your head by this many degrees.</summary>
        public void Turn(float degrees)
        {
            if (degrees == 0f) return;
            Vector3 pivot = head.position;
            transform.RotateAround(pivot, Vector3.up, degrees);
            var turn = Quaternion.Euler(0f, degrees, 0f);
            velocity = turn * velocity;
            for (int i = 0; i < moveSamples.Length; i++) moveSamples[i] = turn * moveSamples[i];
            // Hands come with you instead of dragging across the room.
            foreach (var h in new[] { left, right })
            {
                h.planted = false;
                h.position = Reach(pivot, HandTarget(h));
            }
            wasPlanted = false;
        }

        void SetMode(bool headset)
        {
            usingHeadset = headset;
            modeChosen = true;
            foreach (var driver in poseDrivers)
                if (driver != null) driver.enabled = headset && !posesDrivenExternally;
            SetCursorLocked(!headset);
            velocity = Vector3.zero;
            left.planted = right.planted = wasPlanted = false;
            if (!headset) { desktopPitch = desktopStartPitch; ApplyDesktopPose(); }
            lastHead = head.position;
            left.position = right.position = head.position;
            recenterPending = headset && !posesDrivenExternally;
            if (recenterPending)
            {
                recenterAt = Time.time + 0.2f;
                var inputs = new System.Collections.Generic.List<XRInputSubsystem>();
                SubsystemManager.GetSubsystems(inputs);
                foreach (var input in inputs) input.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor);
            }
        }

        // ------------------------------------------------------------------ headset

        void HeadsetStep(float dt)
        {
            // Once tracking starts, put the player at the spawn point wherever they stand in their room.
            if (recenterPending && Time.time >= recenterAt)
            {
                recenterPending = false;
                Teleport(spawnHead, spawnYaw);
            }

            Vector3 headNow = head.position;
            Vector3 targetL = HandTarget(left), targetR = HandTarget(right);

            // 1. Planted hands hold the body up and move it opposite to how their controllers move.
            Vector3 pushL = HandPush(left, targetL, dt);
            Vector3 pushR = HandPush(right, targetR, dt);
            bool planted = left.planted || right.planted;
            Vector3 move;
            if (planted)
            {
                move = left.planted && right.planted ? (pushL + pushR) * 0.5f : pushL + pushR;
                velocity = Vector3.zero;
                grounded = false;
            }
            else
            {
                if (wasPlanted) Launch();
                Fall(dt);
                move = velocity * dt;
            }

            // 2. Move the body (your head plus a short torso under it) without going through anything.
            Vector3 reached = MoveBody(lastHead, headNow + move, !planted);
            Vector3 shift = reached - headNow;
            transform.position += shift;
            lastHead = reached;

            // 3. Free hands catch up with their controllers and can land on something on the way.
            SettleHand(left, targetL + shift, dt);
            SettleHand(right, targetR + shift, dt);
            wasPlanted = left.planted || right.planted;
        }

        Vector3 HandTarget(Hand h)
        {
            Vector3 offset = h.isLeft ? new Vector3(-handOffset.x, handOffset.y, handOffset.z) : handOffset;
            Vector3 point = h.controller.position + h.controller.rotation * offset;
            Vector3 reach = point - head.position;
            return reach.sqrMagnitude > maxArmLength * maxArmLength ? head.position + reach.normalized * maxArmLength : point;
        }

        // How far a hand wants to move the body this frame.
        Vector3 HandPush(Hand h, Vector3 target, float dt)
        {
            if (h.planted)
            {
                Vector3 off = target - h.anchor;
                bool lifted = Vector3.Dot(off, h.normal) > releaseDistance;
                bool stretched = off.sqrMagnitude > unstickDistance * unstickDistance && !Blocked(head.position, target);
                if (!lifted && !stretched) return h.anchor - target;   // the hand stays put, so the body moves
                h.planted = false;
                h.position = Reach(h.anchor, target);
                return Vector3.zero;
            }
            if (Sweep(h.position, target + Vector3.down * ContactReach, out Vector3 stop, out RaycastHit hit))
            {
                Plant(h, stop, hit, (target - h.position).magnitude / dt);
                return h.anchor - target;
            }
            h.position = target;
            return Vector3.zero;
        }

        void SettleHand(Hand h, Vector3 target, float dt)
        {
            if (h.planted) { h.position = h.anchor; return; }
            if (Sweep(h.position, target, out Vector3 stop, out RaycastHit hit)) Plant(h, stop, hit, (target - h.position).magnitude / dt);
            else h.position = target;
        }

        void Plant(Hand h, Vector3 at, RaycastHit hit, float speed)
        {
            h.planted = true;
            h.anchor = h.position = at;
            h.normal = hit.normal;
            HandTouched?.Invoke(h.isLeft, hit.point, hit.collider);
            if (speed > 0.25f)
            {
                Buzz(h.isLeft, Mathf.Clamp01(speed / 3f) * hapticStrength);
                HandPlanted?.Invoke(h.isLeft, hit.point, speed);
            }
        }

        // Letting go: keep the speed you were moving at, boosted if it was a real swing.
        void Launch()
        {
            Vector3 distance = Vector3.zero;
            float time = 0f;
            for (int i = 0; i < moveSamples.Length && time < jumpSampleTime; i++)
            {
                int k = (sampleIndex - i + moveSamples.Length) % moveSamples.Length;
                if (timeSamples[k] <= 0f) break;
                distance += moveSamples[k];
                time += timeSamples[k];
            }
            Vector3 v = time > 0f ? distance / time : Vector3.zero;
            velocity = v.magnitude > minJumpSpeed ? Vector3.ClampMagnitude(v * jumpMultiplier * ModFlags.Jump, maxJumpSpeed * ModFlags.Jump) : v;
        }

        void Fall(float dt)
        {
            velocity.y -= gravity * ModFlags.Gravity * dt;
            if (grounded)
            {
                float keep = Mathf.Exp(-groundFriction * dt);
                velocity.x *= keep;
                velocity.z *= keep;
            }
            velocity = Vector3.ClampMagnitude(velocity, 20f * Mathf.Max(1f, ModFlags.Jump));
        }

        void UpdateTurning(float dt)
        {
            if (turnMode == TurnMode.None) return;
            float x = turnAction.ReadValue<Vector2>().x;
            if (turnMode == TurnMode.Smooth)
            {
                if (Mathf.Abs(x) > 0.15f) Turn(x * smoothTurnSpeed * dt);
                return;
            }
            if (Mathf.Abs(x) < 0.35f) snapReady = true;
            else if (snapReady && Mathf.Abs(x) > 0.75f)
            {
                snapReady = false;
                Turn(Mathf.Sign(x) * snapTurnAngle);
            }
        }

        static void Buzz(bool isLeft, float amplitude)
        {
            if (amplitude <= 0f) return;
            var device = InputDevices.GetDeviceAtXRNode(isLeft ? XRNode.LeftHand : XRNode.RightHand);
            if (device.isValid) device.SendHapticImpulse(0u, amplitude, 0.04f);
        }

        // ------------------------------------------------------------------ collision

        Vector3 BodyBottom(Vector3 headPos) => headPos + Vector3.down * (bodyHeight - bodyRadius);

        // Slides the body from one spot towards another, stopping at and sliding along whatever is in the way.
        // bottomLift shortens the body from below (keyboard walking leaves the bottom part to its ground probe).
        Vector3 MoveBody(Vector3 from, Vector3 to, bool free, float bottomLift = 0f)
        {
            Vector3 pos = bottomLift > 0f ? from : Depenetrate(from);
            Vector3 lift = Vector3.up * bottomLift;
            Vector3 remaining = to - pos;
            bool hitGround = false;
            for (int i = 0; i < 4; i++)
            {
                float dist = remaining.magnitude;
                if (dist < 1e-6f) break;
                Vector3 dir = remaining / dist;
                if (!Physics.CapsuleCast(pos, BodyBottom(pos) + lift, bodyRadius, dir, out RaycastHit hit, dist + Skin, collisionLayers, QueryTriggerInteraction.Ignore))
                {
                    pos += remaining;
                    break;
                }
                float travel = Mathf.Max(0f, hit.distance - Skin);
                pos += dir * travel;
                remaining = Vector3.ProjectOnPlane(remaining - dir * travel, hit.normal);
                if (hit.normal.y > WalkableY) hitGround = true;
                if (free && Vector3.Dot(velocity, hit.normal) < 0f) velocity = Vector3.ProjectOnPlane(velocity, hit.normal);
            }
            if (free) grounded = hitGround;
            return pos;
        }

        // Pushes the body out of anything it ended up inside (something moved into it, or tracking jumped).
        Vector3 Depenetrate(Vector3 headPos)
        {
            if (bodyCollider == null) return headPos;
            for (int pass = 0; pass < 3; pass++)
            {
                int count = Physics.OverlapCapsuleNonAlloc(headPos, BodyBottom(headPos), bodyRadius, overlaps, collisionLayers, QueryTriggerInteraction.Ignore);
                bool moved = false;
                for (int i = 0; i < count; i++)
                {
                    var other = overlaps[i];
                    if (other == bodyCollider) continue;
                    if (Physics.ComputePenetration(bodyCollider, headPos, Quaternion.identity, other, other.transform.position, other.transform.rotation, out Vector3 dir, out float depth))
                    {
                        headPos += dir * (depth + 0.001f);
                        moved = true;
                    }
                }
                if (!moved) break;
            }
            return headPos;
        }

        // Sweeps a hand-sized sphere; true if it hit something, with where it stopped.
        bool Sweep(Vector3 from, Vector3 to, out Vector3 stop, out RaycastHit hit)
        {
            Vector3 delta = to - from;
            float dist = delta.magnitude;
            stop = to;
            hit = default;
            if (dist < 1e-6f) return false;
            Vector3 dir = delta / dist;
            if (Physics.SphereCast(from, handRadius, dir, out hit, dist + Skin, collisionLayers, QueryTriggerInteraction.Ignore))
            {
                stop = from + dir * Mathf.Max(0f, hit.distance - Skin);
                return true;
            }
            // Already touching something at the start: a thin ray still catches it.
            if (Physics.Raycast(from, dir, out hit, dist + handRadius, collisionLayers, QueryTriggerInteraction.Ignore))
            {
                stop = from + dir * Mathf.Max(0f, hit.distance - handRadius - Skin);
                return true;
            }
            return false;
        }

        Vector3 Reach(Vector3 from, Vector3 to) => Sweep(from, to, out Vector3 stop, out _) ? stop : to;

        bool Blocked(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            return Physics.SphereCast(from, handRadius * 0.5f, d.normalized, out _, d.magnitude, collisionLayers, QueryTriggerInteraction.Ignore);
        }

        void PlaceVisuals()
        {
            PlaceHand(left);
            PlaceHand(right);
            if (bodyCollider != null) bodyCollider.transform.SetPositionAndRotation(head.position, Quaternion.identity);
        }

        void PlaceHand(Hand h)
        {
            if (h.visual == null) return;
            Vector3 offset = h.isLeft ? new Vector3(-handOffset.x, handOffset.y, handOffset.z) : handOffset;
            Quaternion rotation = h.controller.rotation;
            h.visual.SetPositionAndRotation(h.position - rotation * offset, rotation);
        }

        // ------------------------------------------------------------------ mouse and keyboard

        void DesktopLook()
        {
            var keyboard = Keyboard.current;
            var mouse = Mouse.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) SetCursorLocked(false);
            else if (Cursor.lockState != CursorLockMode.Locked && mouse != null && mouse.leftButton.wasPressedThisFrame) SetCursorLocked(true);

            Vector2 look = lookAction != null ? lookAction.ReadValue<Vector2>() : Vector2.zero;
            bool fromMouse = lookAction != null && lookAction.activeControl != null && lookAction.activeControl.device is Pointer;
            if (fromMouse) look = Cursor.lockState == CursorLockMode.Locked ? look * mouseSensitivity : Vector2.zero;
            else look *= stickSensitivity * Time.deltaTime;

            Turn(look.x);
            desktopPitch = Mathf.Clamp(desktopPitch - look.y, -85f, 85f);
            ApplyDesktopPose();
        }

        // Stands in for tracking: a standing head, with both hands held out in front.
        void ApplyDesktopPose()
        {
            Quaternion aim = Quaternion.Euler(desktopPitch, 0f, 0f);
            head.localPosition = new Vector3(0f, DesktopHeadHeight, 0f);
            head.localRotation = aim;
            leftController.localPosition = head.localPosition + aim * new Vector3(-0.2f, -0.3f, 0.35f);
            rightController.localPosition = head.localPosition + aim * new Vector3(0.2f, -0.3f, 0.35f);
            leftController.localRotation = rightController.localRotation = aim;
        }

        void DesktopMove(float dt)
        {
            Vector2 input = moveAction != null ? Vector2.ClampMagnitude(moveAction.ReadValue<Vector2>(), 1f) : Vector2.zero;
            bool sprint = sprintAction != null && sprintAction.IsPressed();
            Vector3 wanted = (transform.right * input.x + transform.forward * input.y) * (sprint ? desktopSprintSpeed : desktopSpeed) * ModFlags.Speed;
            Vector3 flat = Vector3.Lerp(new Vector3(velocity.x, 0f, velocity.z), wanted, 1f - Mathf.Exp(-(grounded ? 12f : 2f) * dt));
            velocity = new Vector3(flat.x, velocity.y, flat.z);
            if (grounded && jumpAction != null && jumpAction.WasPressedThisFrame()) { velocity.y = desktopJumpSpeed * ModFlags.Jump; grounded = false; }
            velocity.y = grounded ? 0f : Mathf.Max(velocity.y - gravity * ModFlags.Gravity * dt, -15f * Mathf.Max(1f, ModFlags.Jump));

            // The body is shortened by a step's height and a ground probe holds it up, so stairs work like a ramp.
            Vector3 headNow = head.position;
            bool wasGrounded = grounded;
            Vector3 pos = MoveBody(lastHead, headNow + velocity * dt, true, desktopStepHeight);
            grounded = false;
            if (velocity.y <= 0.01f && GroundBelow(pos, out float groundY))
            {
                float standY = groundY + bodyHeight;
                if (pos.y - standY <= (wasGrounded ? desktopStepHeight : 0.05f))
                {
                    float y = pos.y < standY ? Mathf.Lerp(pos.y, standY, 1f - Mathf.Exp(-25f * dt)) : standY;
                    if (y > pos.y) y = Mathf.Min(y, pos.y + Headroom(pos));
                    pos.y = y;
                    grounded = true;
                    velocity.y = 0f;
                }
            }
            transform.position += pos - headNow;
            lastHead = pos;

            left.planted = right.planted = false;
            left.position = Reach(head.position, HandTarget(left));
            right.position = Reach(head.position, HandTarget(right));
        }

        // The top of whatever is under the body's middle, found by a narrow probe dropped from the head.
        bool GroundBelow(Vector3 headPos, out float groundY)
        {
            groundY = 0f;
            if (!Physics.SphereCast(headPos, 0.15f, Vector3.down, out RaycastHit hit, bodyHeight + desktopStepHeight, collisionLayers, QueryTriggerInteraction.Ignore)) return false;
            if (hit.normal.y < 0.3f) return false;   // a wall, not ground
            groundY = hit.point.y;
            return true;
        }

        float Headroom(Vector3 headPos)
        {
            return Physics.SphereCast(headPos, bodyRadius, Vector3.up, out RaycastHit hit, 1f, collisionLayers, QueryTriggerInteraction.Ignore) ? Mathf.Max(0f, hit.distance - Skin) : 1f;
        }

        static void SetCursorLocked(bool locked)
        {
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }
    }
}
