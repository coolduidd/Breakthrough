using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace Breakthrough
{
    /// <summary>
    /// What happens when the monster gets you: the controllers jolt, the view floods dark red and goes black,
    /// you wake up back at the start and the view fades back in. It uses a post-processing Volume rather than
    /// a screen overlay, so it works in a headset as well as on a monitor.
    /// </summary>
    [DisallowMultipleComponent]
    public class PlayerCatch : MonoBehaviour
    {
        [SerializeField] ArmLocomotion locomotion;
        [Tooltip("A global Volume whose profile darkens and reddens the view; its weight is animated from 0 to 1.")]
        [SerializeField] Volume fadeVolume;
        [SerializeField] float fadeOutTime = 0.35f;
        [Tooltip("Seconds the view stays black before fading back in.")]
        [SerializeField] float darkTime = 1.3f;
        [SerializeField] float fadeInTime = 1.6f;

        public bool IsCaught { get; private set; }
        public int TimesCaught { get; private set; }
        public event System.Action Caught, Recovered;

        void Awake()
        {
            if (locomotion == null) locomotion = GetComponent<ArmLocomotion>();
            SetFade(0f);
        }

        /// <summary>Plays the caught sequence. whileDark runs once the view is black and you're back at the start.</summary>
        public void Catch(System.Action whileDark = null)
        {
            if (!IsCaught) StartCoroutine(CatchRoutine(whileDark));
        }

        IEnumerator CatchRoutine(System.Action whileDark)
        {
            IsCaught = true;
            TimesCaught++;
            Caught?.Invoke();
            Buzz(XRNode.LeftHand);
            Buzz(XRNode.RightHand);
            for (float t = 0f; t < fadeOutTime; t += Time.deltaTime)
            {
                SetFade(t / fadeOutTime);
                yield return null;
            }
            SetFade(1f);
            if (locomotion != null) locomotion.Respawn();
            whileDark?.Invoke();
            yield return new WaitForSeconds(darkTime);
            for (float t = 0f; t < fadeInTime; t += Time.deltaTime)
            {
                SetFade(1f - t / fadeInTime);
                yield return null;
            }
            SetFade(0f);
            IsCaught = false;
            Recovered?.Invoke();
        }

        void SetFade(float weight)
        {
            if (fadeVolume != null) fadeVolume.weight = Mathf.Clamp01(weight);
        }

        static void Buzz(XRNode node)
        {
            var device = InputDevices.GetDeviceAtXRNode(node);
            if (device.isValid) device.SendHapticImpulse(0u, 1f, 0.5f);
        }
    }
}
