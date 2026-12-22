using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace Breakthrough
{
    /// <summary>
    /// Playing as the monster. While you are the shapeshifter (see ShapeshifterNet), this takes over from your arm
    /// locomotion: you see through its eyes (in the dark, too), walk it on its arms, change into a prop and back, and
    /// grab players to tear them apart. It walks only where the monster can, so it can never get into the safe room.
    /// Headset: left stick walks (click to run), right stick turns, A/X shapeshifts, grip or trigger grabs with that
    /// claw, hold B/Y to stop. Mouse and keyboard: WASD walks, Shift runs, the mouse looks, click grabs, Q shapeshifts,
    /// M stops.
    /// </summary>
    [DefaultExecutionOrder(100)]   // after the monster has walked and been animated
    [DisallowMultipleComponent]
    public class MonsterControl : MonoBehaviour
    {
        [SerializeField] ArmLocomotion locomotion;
        [SerializeField] Transform cameraOffset;
        [SerializeField] Transform leftController, rightController;
        [Tooltip("Your own hands and arms, hidden while you're the monster.")]
        [SerializeField] GameObject[] ownBody;
        [Tooltip("A Volume that lets the monster see in the dark (its weight goes to 1 while you're the monster).")]
        [SerializeField] Volume monsterVision;

        [Header("Moving")]
        [SerializeField] float walkSpeed = 2.4f;
        [SerializeField] float runSpeed = 3.8f;
        [Tooltip("Where its eyes are, from its feet.")]
        [SerializeField] Vector3 eyeOffset = new Vector3(0f, 1.42f, 0.3f);
        [SerializeField] float snapTurnAngle = 45f;
        [SerializeField] float mouseSensitivity = 0.1f;

        [Header("Grabbing")]
        [Tooltip("In a headset, its claws reach this many times as far as your hands.")]
        [SerializeField] float clawScale = 1.6f;
        [Tooltip("A claw this close to part of a player grabs that part, in metres.")]
        [SerializeField] float clawGrabRadius = 0.45f;
        [Tooltip("Without a headset, how far in front of you a click reaches.")]
        [SerializeField] float desktopGrabRange = 1.7f;
        [SerializeField] float grabCooldown = 0.8f;

        ShapeshifterNet net;
        Shapeshifter shifter;
        ShapeshifterBody body;
        NavMeshAgent agent;
        Transform headBone;
        Vector3 headBoneScale, headBase;
        bool active, vr, snapReady = true, cursorWasLocked;
        float yaw, pitch, quitHeld, nextGrab;
        InputAction moveVR, runVR, turnVR, grabLeft, grabRight, shiftVR, quitVR, moveDesktop;

        /// <summary>True while you are playing as the monster.</summary>
        public bool Active => active;

        void Awake()
        {
            if (locomotion == null) locomotion = GetComponent<ArmLocomotion>();
            moveVR = new InputAction("Monster Move", InputActionType.Value, "<XRController>{LeftHand}/{Primary2DAxis}", expectedControlType: "Vector2");
            runVR = new InputAction("Monster Run", InputActionType.Button, "<XRController>{LeftHand}/{Primary2DAxisClick}");
            turnVR = new InputAction("Monster Turn", InputActionType.Value, "<XRController>{RightHand}/{Primary2DAxis}", expectedControlType: "Vector2");
            grabLeft = new InputAction("Monster Grab Left", InputActionType.Button);
            grabLeft.AddBinding("<XRController>{LeftHand}/{GripButton}");
            grabLeft.AddBinding("<XRController>{LeftHand}/{TriggerButton}");
            grabRight = new InputAction("Monster Grab Right", InputActionType.Button);
            grabRight.AddBinding("<XRController>{RightHand}/{GripButton}");
            grabRight.AddBinding("<XRController>{RightHand}/{TriggerButton}");
            shiftVR = new InputAction("Monster Shift", InputActionType.Button);
            shiftVR.AddBinding("<XRController>{LeftHand}/{PrimaryButton}");
            shiftVR.AddBinding("<XRController>{RightHand}/{PrimaryButton}");
            quitVR = new InputAction("Monster Quit", InputActionType.Button);
            quitVR.AddBinding("<XRController>{LeftHand}/{SecondaryButton}");
            quitVR.AddBinding("<XRController>{RightHand}/{SecondaryButton}");
            moveDesktop = InputSystem.actions != null ? InputSystem.actions.FindAction("Player/Move") : null;
        }

        void OnEnable()
        {
            foreach (var a in new[] { moveVR, runVR, turnVR, grabLeft, grabRight, shiftVR, quitVR }) a.Enable();
        }

        void OnDisable()
        {
            foreach (var a in new[] { moveVR, runVR, turnVR, grabLeft, grabRight, shiftVR, quitVR }) a.Disable();
            if (active) End();
        }

        void OnDestroy()
        {
            foreach (var a in new[] { moveVR, runVR, turnVR, grabLeft, grabRight, shiftVR, quitVR }) a.Dispose();
        }

        void Update()
        {
            if (net == null && ShapeshifterNet.Instance != null)
            {
                net = ShapeshifterNet.Instance;
                shifter = net.GetComponent<Shapeshifter>();
                agent = net.GetComponent<NavMeshAgent>();
                body = net.GetComponentInChildren<ShapeshifterBody>(true);
            }
            bool should = net != null && net.IsLocalController;
            if (should != active) { if (should) Begin(); else End(); }
            if (active) Drive(Time.deltaTime);
        }

        void LateUpdate()
        {
            if (active) PlaceView();
        }

        // ------------------------------------------------------------------ becoming the monster, and stopping

        void Begin()
        {
            active = true;
            vr = locomotion.UsingHeadset;
            locomotion.enabled = false;
            foreach (var o in ownBody) if (o != null) o.SetActive(false);
            if (monsterVision != null) monsterVision.weight = 1f;
            if (!agent.enabled) agent.enabled = true;
            agent.Warp(net.transform.position);
            agent.updateRotation = false;
            if (agent.isOnNavMesh) { agent.ResetPath(); agent.isStopped = true; }   // it goes where you push it
            yaw = net.transform.eulerAngles.y;
            pitch = 12f;
            headBone = body != null ? body.HeadBone : null;
            if (headBone != null) { headBoneScale = headBone.localScale; headBone.localScale = Vector3.zero; }   // so you don't see the inside of its head
            if (body != null) body.handsDriven = vr;
            if (vr)
            {
                // Face the way it faces; where your head is now becomes the middle of its eyes.
                transform.RotateAround(locomotion.Head.position, Vector3.up, Mathf.DeltaAngle(Yaw(locomotion.Head), yaw));
                headBase = cameraOffset.InverseTransformPoint(locomotion.Head.position);
            }
            else
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
            cursorWasLocked = Cursor.lockState == CursorLockMode.Locked;
            PlaceView();
        }

        void End()
        {
            active = false;
            if (body != null) body.handsDriven = false;
            if (headBone != null) headBone.localScale = headBoneScale;
            if (agent != null && !NetState.HasAuthority) agent.enabled = false;
            foreach (var o in ownBody) if (o != null) o.SetActive(true);
            if (monsterVision != null) monsterVision.weight = 0f;
            locomotion.enabled = true;
            locomotion.Respawn();   // you wake up back in the safe room
        }

        // ------------------------------------------------------------------ moving, shapeshifting, grabbing

        void Drive(float dt)
        {
            if (!agent.enabled) { agent.enabled = true; agent.Warp(net.transform.position); }   // the host's own monster brain switched it off
            var keyboard = Keyboard.current;
            var mouse = Mouse.current;

            if (vr)
            {
                float x = turnVR.ReadValue<Vector2>().x;
                if (snapReady && Mathf.Abs(x) > 0.7f) { snapReady = false; transform.RotateAround(locomotion.Head.position, Vector3.up, Mathf.Sign(x) * snapTurnAngle); }
                else if (Mathf.Abs(x) < 0.3f) snapReady = true;
                yaw = Yaw(locomotion.Head);
            }
            else
            {
                if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
                else if (Cursor.lockState != CursorLockMode.Locked && mouse != null && mouse.leftButton.wasPressedThisFrame) { Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false; }
                if (mouse != null && Cursor.lockState == CursorLockMode.Locked)
                {
                    Vector2 look = mouse.delta.ReadValue() * mouseSensitivity;
                    yaw += look.x;
                    pitch = Mathf.Clamp(pitch - look.y, -80f, 80f);
                }
            }

            // Walk (a disguised monster can't: props don't move).
            Vector2 input = vr ? moveVR.ReadValue<Vector2>() : (moveDesktop != null ? moveDesktop.ReadValue<Vector2>() : Vector2.zero);
            bool running = vr ? runVR.IsPressed() : keyboard != null && keyboard.leftShiftKey.isPressed;
            if (shifter.TargetForm != 0 || shifter.IsShifting) input = Vector2.zero;
            Vector3 wish = Quaternion.Euler(0f, yaw, 0f) * new Vector3(input.x, 0f, input.y);
            if (wish.sqrMagnitude > 1f) wish.Normalize();
            if (agent.isOnNavMesh && wish.sqrMagnitude > 1e-4f) agent.Move(wish * (running ? runSpeed : walkSpeed) * dt);
            var monster = net.transform;
            monster.rotation = Quaternion.Slerp(monster.rotation, Quaternion.Euler(0f, yaw, 0f), 1f - Mathf.Exp(-10f * dt));

            // Change into a prop, or back.
            if ((vr && shiftVR.WasPressedThisFrame()) || (!vr && keyboard != null && keyboard.qKey.wasPressedThisFrame))
                net.RequestShift(shifter.TargetForm == 0 ? Random.Range(1, shifter.FormCount) : 0);

            // Grab.
            if (Time.time >= nextGrab && shifter.TargetForm == 0 && !shifter.IsShifting)
            {
                if (vr)
                {
                    if (grabLeft.WasPressedThisFrame()) TryClaw(leftController);
                    if (grabRight.WasPressedThisFrame()) TryClaw(rightController);
                }
                else if (mouse != null && mouse.leftButton.wasPressedThisFrame && cursorWasLocked) TryBite();
            }
            cursorWasLocked = Cursor.lockState == CursorLockMode.Locked;

            // Stop being the monster.
            if (vr)
            {
                quitHeld = quitVR.IsPressed() ? quitHeld + dt : 0f;
                if (quitHeld > 1f) { quitHeld = 0f; net.RequestControl(false); }
            }
            else if (keyboard != null && keyboard.mKey.wasPressedThisFrame) net.RequestControl(false);

            // Its claws follow your hands.
            if (vr && body != null)
            {
                body.leftHandTarget = Claw(leftController);
                body.rightHandTarget = Claw(rightController);
            }
        }

        Vector3 Eye()
        {
            var monster = net.transform;
            return monster.position + Quaternion.Euler(0f, monster.eulerAngles.y, 0f) * eyeOffset;
        }

        // You see through its eyes. In a headset your own head still moves the view a little, for comfort.
        void PlaceView()
        {
            Vector3 eye = Eye();
            if (vr) transform.position += eye - cameraOffset.TransformPoint(headBase);
            else locomotion.Head.SetPositionAndRotation(eye, Quaternion.Euler(pitch, yaw, 0f));
        }

        Vector3 Claw(Transform controller)
        {
            Vector3 head = locomotion.Head.position;
            return head + (controller.position - head) * clawScale;
        }

        void TryClaw(Transform controller)
        {
            Vector3 claw = Claw(controller);
            NetworkPlayer best = null;
            BodyPart bestPart = BodyPart.Body;
            float bestDistance = float.MaxValue;
            foreach (var p in Victims())
                foreach (BodyPart part in System.Enum.GetValues(typeof(BodyPart)))
                {
                    float reach = clawGrabRadius + (part == BodyPart.Body ? 0.2f : 0f);
                    float d = Vector3.Distance(claw, p.PartCenter(part));
                    if (d < reach && d < bestDistance) { best = p; bestPart = part; bestDistance = d; }
                }
            if (best != null) Grab(best, bestPart);
        }

        // Without a headset: a lunge at whoever is in front, tearing off whatever you're looking at.
        void TryBite()
        {
            var eye = locomotion.Head;
            NetworkPlayer best = null;
            float bestScore = float.MaxValue;
            foreach (var p in Victims())
            {
                float distance = Vector3.Distance(p.Head.position, eye.position);
                float angle = Vector3.Angle(eye.forward, p.Head.position - eye.position);
                if (distance > desktopGrabRange || angle > 50f) continue;
                float score = angle + distance * 20f;
                if (score < bestScore) { best = p; bestScore = score; }
            }
            if (body != null) body.Lunge(best != null ? best.Head.position : eye.position + eye.forward * 1.2f);
            nextGrab = Time.time + grabCooldown;
            if (best == null) return;
            BodyPart part = BodyPart.Body;
            float bestAngle = float.MaxValue;
            foreach (BodyPart candidate in System.Enum.GetValues(typeof(BodyPart)))
            {
                float a = Vector3.Angle(eye.forward, best.PartCenter(candidate) - eye.position) * (candidate == BodyPart.Head ? 0.7f : 1f);
                if (a < bestAngle) { bestAngle = a; part = candidate; }
            }
            Grab(best, part);
        }

        System.Collections.Generic.IEnumerable<NetworkPlayer> Victims()
        {
            foreach (var p in NetworkPlayer.All)
                if (p != null && p.IsSpawned && !p.IsOwner && !p.IsMonster && !SafeZone.Contains(p.Head.position)) yield return p;
        }

        void Grab(NetworkPlayer victim, BodyPart part)
        {
            nextGrab = Time.time + grabCooldown;
            Vector3 pull = (Eye() - victim.PartCenter(part)).normalized + Vector3.up * 0.35f;   // it comes away towards you
            net.RequestGrab(victim, part, pull);
        }

        static float Yaw(Transform t)
        {
            Vector3 f = t.forward;
            f.y = 0f;
            if (f.sqrMagnitude < 0.04f) { f = t.up * -Mathf.Sign(t.forward.y); f.y = 0f; }
            return f.sqrMagnitude < 1e-6f ? t.eulerAngles.y : Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }
    }
}
