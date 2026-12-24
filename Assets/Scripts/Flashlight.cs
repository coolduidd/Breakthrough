using UnityEngine;
using UnityEngine.InputSystem;

namespace Breakthrough
{
    /// <summary>
    /// A flashlight. A on the right VR controller, F on a keyboard or the right bumper on a gamepad turns it on and off.
    /// With a follow speed above 0 the beam trails a little behind its parent, like a light held loosely;
    /// at 0 it points exactly where its parent (such as a tracked hand) points.
    /// To change the button, add a Button action named "Flashlight" to the Player map
    /// in Assets/InputSystem_Actions.inputactions; this script uses it when it's there.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Light))]
    public class Flashlight : MonoBehaviour
    {
        [SerializeField] bool startOn;
        [Tooltip("How quickly the beam catches up with where you look. Lower trails further behind.")]
        [SerializeField] float followSpeed = 14f;
        [Tooltip("Closer than this to a surface, the beam dims so walls right in front of you don't turn white. 0 turns this off.")]
        [SerializeField] float closeDimDistance = 2.5f;

        Light beam;
        InputAction toggleAction;
        bool ownsAction;
        Quaternion heldRotation;
        float baseIntensity, dim = 1f;

        public bool IsOn => beam != null && beam.enabled;

        void Awake()
        {
            beam = GetComponent<Light>();
            baseIntensity = beam.intensity;
            beam.enabled = startOn;

            var actions = InputSystem.actions;
            toggleAction = actions != null ? actions.FindAction("Player/Flashlight") : null;
            if (toggleAction == null)
            {
                toggleAction = new InputAction("Flashlight", InputActionType.Button);
                toggleAction.AddBinding("<Keyboard>/f");
                toggleAction.AddBinding("<Gamepad>/rightShoulder");
                toggleAction.AddBinding("<XRController>{RightHand}/primaryButton");
                ownsAction = true;
            }
        }

        void OnEnable()
        {
            toggleAction.Enable();
            heldRotation = transform.parent != null ? transform.parent.rotation : transform.rotation;
        }

        void OnDisable()
        {
            if (ownsAction) toggleAction.Disable();
        }

        void OnDestroy()
        {
            if (ownsAction) toggleAction.Dispose();
        }

        public void SetOn(bool on)
        {
            if (on && !beam.enabled)
            {
                dim = DimTarget();   // no bright flash when switching on facing a wall
                beam.intensity = baseIntensity * dim * ModFlags.Flashlight;
            }
            beam.enabled = on;
        }

        public void Toggle() => SetOn(!beam.enabled);

        void Update()
        {
            if (toggleAction.WasPressedThisFrame()) Toggle();
        }

        void LateUpdate()
        {
            Transform hand = transform.parent;
            if (hand != null && followSpeed > 0f)
            {
                heldRotation = Quaternion.Slerp(heldRotation, hand.rotation, 1f - Mathf.Exp(-followSpeed * Time.deltaTime));
                transform.rotation = heldRotation;
            }

            if (beam.enabled)
            {
                dim = Mathf.Lerp(dim, DimTarget(), 1f - Mathf.Exp(-10f * Time.deltaTime));
                beam.intensity = baseIntensity * dim * ModFlags.Flashlight;
            }
        }

        // Light gets stronger with the square of how close a surface is, so near walls get a dimmer beam.
        float DimTarget()
        {
            if (closeDimDistance <= 0f) return 1f;
            if (!Physics.Raycast(transform.position, transform.forward, out RaycastHit hit, closeDimDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return 1f;
            float near = hit.distance / closeDimDistance;
            return Mathf.Max(near * near, 0.05f);
        }
    }
}
