using System.Collections;
using UnityEngine;

namespace Breakthrough
{
    /// <summary>
    /// A monster that can take other shapes. Each form is a child object with its own model and collider:
    /// the first is its true form, the rest are disguises. It waits disguised, and when the player's head
    /// comes close it shudders, collapses and grows back as itself.
    /// </summary>
    [DisallowMultipleComponent]
    public class Shapeshifter : MonoBehaviour
    {
        [Tooltip("Its forms. The first is the true form; the others are disguises.")]
        [SerializeField] GameObject[] forms;
        [Tooltip("The form it starts in.")]
        [SerializeField] int startForm = 1;
        [Tooltip("Reveal and hide by distance on its own. Turn off when something else (like ShapeshifterHunter) decides.")]
        [SerializeField] bool autoReveal = true;
        [Tooltip("It reveals itself when the player's head comes this close, in metres.")]
        [SerializeField] float revealDistance = 3.5f;
        [Tooltip("It takes a disguise again when the player is this far away. 0 means it stays revealed.")]
        [SerializeField] float hideDistance = 0f;
        [Tooltip("Seconds a change of shape takes.")]
        [SerializeField] float shiftDuration = 0.8f;
        [Tooltip("Plays when it changes shape (optional).")]
        [SerializeField] ParticleSystem shiftEffect;

        [Header("True form idle")]
        [SerializeField] float breatheAmount = 0.025f;
        [SerializeField] float breatheSpeed = 1.4f;
        [Tooltip("How often it twitches, per second.")]
        [SerializeField] float twitchRate = 0.35f;

        public int CurrentForm { get; private set; }
        /// <summary>The form it is changing into, or its current form when it isn't changing.</summary>
        public int TargetForm { get; private set; }
        public int FormCount => forms.Length;
        public bool IsRevealed => CurrentForm == 0;
        public bool IsShifting => shifting != null;
        /// <summary>Raised when it starts changing shape, with the form it's changing into.</summary>
        public event System.Action<int> ShiftStarted;
        /// <summary>Raised after it finishes changing shape, with the new form's index.</summary>
        public event System.Action<int> Shifted;

        Transform target;
        Coroutine shifting;
        Vector3[] baseScales;
        Quaternion[] baseRotations;
        float twitchTime, twitchAngle, sinceTwitch = 10f;
        bool trueFormAnimates;

        void Awake()
        {
            baseScales = new Vector3[forms.Length];
            baseRotations = new Quaternion[forms.Length];
            for (int i = 0; i < forms.Length; i++)
            {
                baseScales[i] = forms[i].transform.localScale;
                baseRotations[i] = forms[i].transform.localRotation;
            }
            trueFormAnimates = forms[0].GetComponent<ShapeshifterBody>() != null;   // it breathes and twitches through its bones instead
            CurrentForm = TargetForm = Mathf.Clamp(startForm, 0, forms.Length - 1);
            for (int i = 0; i < forms.Length; i++) forms[i].SetActive(i == CurrentForm);
        }

        /// <summary>Becomes another form instantly, with no transformation (for when nobody can see it).</summary>
        public void SetForm(int form)
        {
            form = Mathf.Clamp(form, 0, forms.Length - 1);
            if (shifting != null) { StopCoroutine(shifting); shifting = null; }
            for (int i = 0; i < forms.Length; i++)
            {
                forms[i].transform.localScale = baseScales[i];
                forms[i].transform.localRotation = baseRotations[i];
                forms[i].SetActive(i == form);
            }
            CurrentForm = TargetForm = form;
            Shifted?.Invoke(form);
        }

        void Update()
        {
            if (target == null && Camera.main != null) target = Camera.main.transform;
            if (autoReveal && target != null && !IsShifting)
            {
                Vector3 offset = target.position - transform.position;
                offset.y = 0f;
                float distance = offset.magnitude;
                if (!IsRevealed && distance < revealDistance) ShiftTo(0);
                else if (IsRevealed && hideDistance > 0f && distance > hideDistance && forms.Length > 1) ShiftTo(Random.Range(1, forms.Length));
            }
            if (IsRevealed && !IsShifting && !trueFormAnimates) Idle();
        }

        /// <summary>Changes into another form (0 is the true form).</summary>
        public void ShiftTo(int form)
        {
            form = Mathf.Clamp(form, 0, forms.Length - 1);
            if (form == CurrentForm && !IsShifting) return;
            if (shifting != null) StopCoroutine(shifting);
            TargetForm = form;
            shifting = StartCoroutine(Shift(form));
        }

        IEnumerator Shift(int form)
        {
            ShiftStarted?.Invoke(form);
            if (shiftEffect != null)
            {
                shiftEffect.Stop(true, ParticleSystemStopBehavior.StopEmitting);   // restart even if the last puff is still fading
                shiftEffect.Play(true);
            }

            // Collapse: squash down and twist while shuddering.
            var from = forms[CurrentForm].transform;
            Vector3 fromScale = baseScales[CurrentForm];
            Quaternion fromRotation = baseRotations[CurrentForm];
            float half = shiftDuration * 0.45f;
            for (float t = 0f; t < half; t += Time.deltaTime)
            {
                float k = t / half;
                float shudder = Mathf.Sin(t * 70f) * 0.06f * (1f - k);
                from.localScale = Vector3.Scale(fromScale, new Vector3(1f + 0.35f * k + shudder, Mathf.Lerp(1f, 0.08f, k * k), 1f + 0.35f * k - shudder));
                from.localRotation = fromRotation * Quaternion.Euler(0f, 160f * k * k, 0f);
                yield return null;
            }
            from.localScale = fromScale;
            from.localRotation = fromRotation;
            from.gameObject.SetActive(false);

            // Grow back as the new form, overshooting a little.
            CurrentForm = form;
            var to = forms[form].transform;
            Vector3 toScale = baseScales[form];
            Quaternion toRotation = baseRotations[form];
            to.gameObject.SetActive(true);
            float rest = shiftDuration - half;
            for (float t = 0f; t < rest; t += Time.deltaTime)
            {
                float k = t / rest;
                float grow = 1f + Mathf.Sin(k * Mathf.PI * 2.5f) * 0.18f * (1f - k);   // springy overshoot
                float height = Mathf.SmoothStep(0.08f, 1f, Mathf.Clamp01(k * 1.6f)) * grow;
                to.localScale = Vector3.Scale(toScale, new Vector3(Mathf.Lerp(1.35f, 1f, k), height, Mathf.Lerp(1.35f, 1f, k)));
                to.localRotation = toRotation * Quaternion.Euler(0f, -160f * (1f - k) * (1f - k), 0f);
                yield return null;
            }
            to.localScale = toScale;
            to.localRotation = toRotation;
            shifting = null;
            Shifted?.Invoke(form);
        }

        // Breathing and the odd twitch, so the true form never looks quite still.
        void Idle()
        {
            var body = forms[0].transform;
            float breathe = Mathf.Sin(Time.time * breatheSpeed * Mathf.PI * 2f) * breatheAmount;
            body.localScale = Vector3.Scale(baseScales[0], new Vector3(1f - breathe * 0.5f, 1f + breathe, 1f - breathe * 0.5f));

            twitchTime -= Time.deltaTime;
            sinceTwitch += Time.deltaTime;
            if (twitchTime <= 0f)
            {
                twitchTime = Random.Range(0.5f, 2f) / Mathf.Max(0.01f, twitchRate);
                twitchAngle = Random.Range(-9f, 9f);
                sinceTwitch = 0f;
            }
            float jerk = Mathf.Exp(-sinceTwitch * 7f);   // snaps round, then eases back
            body.localRotation = baseRotations[0] * Quaternion.Euler(0f, twitchAngle * jerk, twitchAngle * 0.25f * jerk);
        }
    }
}
