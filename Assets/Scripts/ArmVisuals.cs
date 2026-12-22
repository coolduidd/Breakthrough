using UnityEngine;

namespace Breakthrough
{
    /// <summary>
    /// Draws the player's arms from shoulders under the head to wherever the hands are, bending the elbows
    /// outward. The arm pieces are modelled along +Z and stretched to fit when the hands reach far.
    /// </summary>
    [DisallowMultipleComponent]
    public class ArmVisuals : MonoBehaviour
    {
        [SerializeField] Transform head;
        [SerializeField] Transform leftHand, rightHand;
        [SerializeField] Transform leftUpper, leftLower, rightUpper, rightLower;
        [Tooltip("Length the arm piece models were made at, in metres.")]
        [SerializeField] float modelLength = 0.3f;
        [SerializeField] float upperArmLength = 0.32f;
        [SerializeField] float forearmLength = 0.32f;
        [Tooltip("Right shoulder position relative to the head (mirrored for the left).")]
        [SerializeField] Vector3 shoulderOffset = new Vector3(0.17f, -0.24f, -0.07f);
        [Tooltip("Wrist position relative to each hand.")]
        [SerializeField] Vector3 wristOffset = new Vector3(0f, 0f, -0.07f);
        [Tooltip("Optional body that hangs under the head and turns with the shoulders (modelled around the eye point).")]
        [SerializeField] Transform torso;

        float bodyYaw;
        bool started;

        void LateUpdate()
        {
            if (head == null) return;
            float headYaw = HeadYaw(head);
            bodyYaw = started ? Mathf.LerpAngle(bodyYaw, headYaw, 1f - Mathf.Exp(-6f * Time.deltaTime)) : headYaw;   // shoulders follow the head a little late
            started = true;
            Quaternion body = Quaternion.Euler(0f, bodyYaw, 0f);
            if (torso != null) torso.SetPositionAndRotation(head.position, body);
            Arm(body, -1f, leftHand, leftUpper, leftLower);
            Arm(body, 1f, rightHand, rightUpper, rightLower);
        }

        // Which way the head faces around the vertical, even when looking straight up or down.
        static float HeadYaw(Transform head)
        {
            Vector3 f = head.forward;
            f.y = 0f;
            if (f.sqrMagnitude < 0.04f) { f = head.up * -Mathf.Sign(head.forward.y); f.y = 0f; }
            return f.sqrMagnitude < 1e-6f ? head.eulerAngles.y : Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }

        void Arm(Quaternion body, float side, Transform hand, Transform upper, Transform lower)
        {
            if (hand == null || upper == null || lower == null) return;
            Vector3 shoulder = head.position + body * new Vector3(shoulderOffset.x * side, shoulderOffset.y, shoulderOffset.z);
            Vector3 wrist = hand.position + hand.rotation * wristOffset;
            Vector3 pole = body * new Vector3(side, -0.7f, -0.6f);   // elbows point out, down and back
            Vector3 elbow = Elbow(shoulder, wrist, pole);
            Place(upper, shoulder, elbow, pole);
            Place(lower, elbow, wrist, pole);
        }

        Vector3 Elbow(Vector3 shoulder, Vector3 wrist, Vector3 pole)
        {
            Vector3 toWrist = wrist - shoulder;
            float reach = toWrist.magnitude;
            if (reach < 1e-4f) return shoulder + pole.normalized * upperArmLength;
            Vector3 dir = toWrist / reach;
            float total = upperArmLength + forearmLength;
            if (reach >= total) return shoulder + dir * (upperArmLength * reach / total);   // straight, stretched
            reach = Mathf.Max(reach, Mathf.Abs(upperArmLength - forearmLength) + 1e-3f);
            float along = (upperArmLength * upperArmLength - forearmLength * forearmLength + reach * reach) / (2f * reach);
            float outward = Mathf.Sqrt(Mathf.Max(0f, upperArmLength * upperArmLength - along * along));
            Vector3 bend = Vector3.ProjectOnPlane(pole, dir);
            if (bend.sqrMagnitude < 1e-6f) bend = Vector3.ProjectOnPlane(Vector3.down, dir);
            return shoulder + dir * along + bend.normalized * outward;
        }

        void Place(Transform piece, Vector3 from, Vector3 to, Vector3 up)
        {
            Vector3 d = to - from;
            float length = d.magnitude;
            if (length < 1e-4f) return;
            piece.SetPositionAndRotation(from, Quaternion.LookRotation(d / length, up));
            piece.localScale = new Vector3(1f, 1f, length / modelLength);
        }
    }
}
