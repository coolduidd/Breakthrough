using UnityEngine;

namespace Breakthrough
{
    /// <summary>
    /// Plays a tap from the hand that hits something: soft for a touch, loud and deep for a slap.
    /// (Loud slaps also carry to the shapeshifter, which listens for them.)
    /// </summary>
    [DisallowMultipleComponent]
    public class HandTapSounds : MonoBehaviour
    {
        [SerializeField] ArmLocomotion locomotion;
        [Tooltip("Audio sources that sit on each hand.")]
        [SerializeField] AudioSource leftSource, rightSource;
        [SerializeField] AudioClip[] taps;
        [Tooltip("Hand speed, in metres per second, that plays a tap at full volume.")]
        [SerializeField] float fullVolumeSpeed = 3f;

        void OnEnable()
        {
            if (locomotion == null) locomotion = GetComponent<ArmLocomotion>();
            if (locomotion != null) locomotion.HandPlanted += OnTap;
        }

        void OnDisable()
        {
            if (locomotion != null) locomotion.HandPlanted -= OnTap;
        }

        void OnTap(bool isLeft, Vector3 point, float speed)
        {
            var source = isLeft ? leftSource : rightSource;
            if (source == null || taps == null || taps.Length == 0) return;
            float hard = Mathf.Clamp01(speed / fullVolumeSpeed);
            source.pitch = Random.Range(0.92f, 1.08f) * Mathf.Lerp(1.15f, 0.85f, hard);
            source.PlayOneShot(taps[Random.Range(0, taps.Length)], Mathf.Lerp(0.15f, 1f, hard));
        }
    }
}
