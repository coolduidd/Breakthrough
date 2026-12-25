using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace Breakthrough
{
    /// <summary>
    /// The shapeshifter's hunting brain. It waits disguised as a prop and gives itself away when someone's head comes
    /// close, when they touch it, when they slap something loudly nearby, or when it gets tired of waiting. Then it
    /// chases them on its arms. If it loses them it searches where it last saw or heard them, then slips off to a new
    /// hiding spot and becomes a prop again. If it catches you, the view goes dark and you wake up back at the start.
    /// In an online room the host's copy decides everything and the others only show it (see ShapeshifterNet).
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(NavMeshAgent), typeof(Shapeshifter))]
    public class ShapeshifterHunter : MonoBehaviour
    {
        public enum State { Lurking, Revealing, Hunting, Searching, Catching, Relocating }
        public const ulong NoTarget = ulong.MaxValue;

        [Header("Who it hunts when playing solo")]
        [SerializeField] ArmLocomotion player;
        [SerializeField] PlayerCatch playerCatch;

        [Header("Waiting in disguise")]
        [Tooltip("It reveals itself when a head comes this close, in metres.")]
        [SerializeField] float revealDistance = 2.5f;
        [Tooltip("Seconds it waits in disguise before it comes looking anyway (a random time between these).")]
        [SerializeField] Vector2 lurkTime = new Vector2(25f, 45f);
        [Tooltip("How far a hand slap carries, in metres for each m/s the hand was moving.")]
        [SerializeField] float hearingPerSpeed = 3f;
        [SerializeField] float maxHearing = 14f;

        [Header("Chasing")]
        [SerializeField] float huntSpeed = 2.4f;
        [Tooltip("Its speed surges with each pull of its arms, by this fraction.")]
        [SerializeField, Range(0f, 0.8f)] float surge = 0.35f;
        [SerializeField] float catchDistance = 0.85f;
        [Tooltip("The highest point above its floor that it can grab.")]
        [SerializeField] float reach = 2f;
        [Tooltip("Seconds without seeing who it's after before it goes searching.")]
        [SerializeField] float loseSightTime = 5f;
        [Tooltip("Seconds it keeps trying when it can't get to someone (say they climbed out of reach).")]
        [SerializeField] float giveUpTime = 10f;
        [Tooltip("In a room, it switches to someone else it can see when they're this much closer, in metres.")]
        [SerializeField] float switchMargin = 1.5f;
        [Tooltip("In a room, seconds it holds on after catching someone before it slinks off to hide.")]
        [SerializeField] float catchHold = 1.2f;
        [Tooltip("New hiding spots are at least this far from everyone.")]
        [SerializeField] float hideAwayDistance = 7f;
        [Tooltip("Hiding spots higher than this above its starting floor are skipped (keeps the stairs clear).")]
        [SerializeField] float maxHideHeight = 0.5f;

        [Header("Sounds (optional)")]
        [Tooltip("Looping breath, louder while it hunts.")]
        [SerializeField] AudioSource breathSource;
        [Tooltip("Plays its shriek, scream, shapeshifting and hand slaps.")]
        [SerializeField] AudioSource voiceSource;
        [SerializeField] AudioClip shriek, scream, shiftSound, slapSound;

        public State CurrentState => state;
        /// <summary>Who it's after (null when nobody).</summary>
        public IHuntTarget Target => target;
        public ulong TargetId => target != null ? target.TargetId : NoTarget;
        /// <summary>True when this machine decides what it does (solo, or hosting a room, with no player as the monster).</summary>
        public bool HasAuthority => authority;
        /// <summary>True while a player is playing as the monster: this brain then rests on every machine.</summary>
        public bool PlayerControlled { get; set; }
        public event System.Action<State> StateChanged;

        NavMeshAgent agent;
        Shapeshifter shifter;
        ShapeshifterBody body;
        State state;
        IHuntTarget target;
        LocalHuntTarget solo;
        readonly List<IHuntTarget> targets = new List<IHuntTarget>();
        bool authority = true;
        float stateTime, lurkUntil, graceUntil, unseen, unreachable, repathAt, retargetAt, pull, homeHeight, turnDirection = 1f;
        Vector3 lastKnown;
        Vector3[] navVertices;
        int[] navIndices;
        float[] navAreas;
        float navTotalArea;

        void Awake()
        {
            agent = GetComponent<NavMeshAgent>();
            shifter = GetComponent<Shapeshifter>();
            body = GetComponentInChildren<ShapeshifterBody>(true);
        }

        void Start()
        {
            if (player == null) player = FindAnyObjectByType<ArmLocomotion>();
            if (playerCatch == null && player != null) playerCatch = player.GetComponent<PlayerCatch>();
            if (player != null)
            {
                solo = new LocalHuntTarget(player, playerCatch);
                player.HandPlanted += OnLocalHand;
            }
            NetworkPlayer.HandHeard += OnRemoteHand;
            if (body != null) body.HandSlapped += OnOwnHand;
            shifter.ShiftStarted += OnShiftStarted;
            homeHeight = transform.position.y;
            CacheNavMesh();
            if (breathSource != null) breathSource.volume = 0f;
            authority = NetState.HasAuthority && !PlayerControlled;
            if (authority) EnterLurk(3f);
            else agent.enabled = false;
        }

        void OnDestroy()
        {
            if (player != null) player.HandPlanted -= OnLocalHand;
            NetworkPlayer.HandHeard -= OnRemoteHand;
            if (body != null) body.HandSlapped -= OnOwnHand;
            if (shifter != null) shifter.ShiftStarted -= OnShiftStarted;
        }

        void Update()
        {
            bool nowAuthority = NetState.HasAuthority && !PlayerControlled;
            if (nowAuthority != authority) SetAuthority(nowAuthority);
            if (authority) ThinkUnlessFrozen();
            UpdateBreath();
        }

        // ------------------------------------------------------------------ mod panel hooks (see ModPanel)

        bool modFrozen, modWasStopped;

        // The mod panel's freeze switch stops the brain and the legs; unfreezing carries on where it was.
        void ThinkUnlessFrozen()
        {
            bool agentReady = agent.enabled && agent.isOnNavMesh;
            if (ModFlags.FreezeMonsters)
            {
                if (!modFrozen && agentReady)
                {
                    modFrozen = true;
                    modWasStopped = agent.isStopped;
                    agent.isStopped = true;
                }
                return;
            }
            if (modFrozen)
            {
                modFrozen = false;
                if (agentReady) agent.isStopped = modWasStopped;
            }
            Think();
        }

        /// <summary>Mod panel: stop hiding and go after the nearest player now. False if it can't.</summary>
        public bool ModHuntNow()
        {
            if (!authority || !isActiveAndEnabled || !agent.enabled || !agent.isOnNavMesh) return false;
            if (state == State.Revealing || state == State.Hunting || state == State.Catching) return true;
            GatherTargets();
            var anyone = Nearest(false, float.MaxValue);
            if (anyone == null) return false;
            SetTarget(anyone);
            Reveal();
            return true;
        }

        /// <summary>Mod panel: jump straight to a spot on the NavMesh.</summary>
        public void ModWarp(Vector3 point)
        {
            if (!authority) return;
            if (agent.enabled) agent.Warp(point);
            else transform.position = point;
        }

        // ------------------------------------------------------------------ who's in charge

        void SetAuthority(bool has)
        {
            authority = has;
            if (!has)
            {
                // Joined someone else's room: their monster drives this one now.
                agent.enabled = false;
                return;
            }
            // Back in charge (left a room): carry on from wherever the host's monster left it.
            agent.enabled = true;
            agent.Warp(transform.position);
            SetTarget(null);
            if (shifter.IsRevealed || shifter.TargetForm == 0) Relocate();
            else EnterLurk(3f);
        }

        void Think()
        {
            if (!agent.isOnNavMesh) return;
            GatherTargets();
            stateTime += Time.deltaTime;
            pull = Mathf.MoveTowards(pull, 0f, Time.deltaTime * 4f);
            switch (state)
            {
                case State.Lurking: UpdateLurking(); break;
                case State.Revealing: UpdateRevealing(); break;
                case State.Hunting: UpdateHunting(); break;
                case State.Searching: UpdateSearching(); break;
                case State.Catching: if (NetState.Online && stateTime > catchHold) Relocate(); break;
                case State.Relocating: UpdateRelocating(); break;
            }
        }

        // Solo, that's you; in a room, everyone in it.
        void GatherTargets()
        {
            targets.Clear();
            if (NetState.Online)
            {
                foreach (var p in NetworkPlayer.All)
                    if (p != null && p.IsSpawned) targets.Add(p);
                if (target == solo && NetworkPlayer.Local != null) SetTarget(NetworkPlayer.Local);   // just started hosting
            }
            else if (solo != null) targets.Add(solo);

            if (target != null && !targets.Contains(target))
            {
                // They left (or the room ended).
                SetTarget(null);
                if (state == State.Hunting || state == State.Revealing) Search();
            }
        }

        // ------------------------------------------------------------------ states

        void SetState(State next)
        {
            var previous = state;
            state = next;
            stateTime = 0f;
            Present(previous, next, target != null ? target.Head : null, true);
            StateChanged?.Invoke(next);
        }

        void SetTarget(IHuntTarget t)
        {
            target = t;
            if (body != null && Staring(state)) body.lookTarget = t != null ? t.Head : null;
        }

        void EnterLurk(float grace)
        {
            SetTarget(null);
            SetState(State.Lurking);
            agent.isStopped = true;
            agent.ResetPath();
            graceUntil = Time.time + grace;
            lurkUntil = Time.time + Random.Range(lurkTime.x, lurkTime.y);
        }

        void UpdateLurking()
        {
            if (shifter.IsShifting || Time.time < graceUntil) return;
            var close = Nearest(true, revealDistance);
            if (close != null) { SetTarget(close); Reveal(); return; }
            if (Time.time >= lurkUntil)
            {
                // Tired of waiting: it goes after whoever is nearest, wherever they are.
                var anyone = Nearest(false, float.MaxValue);
                if (anyone != null) { SetTarget(anyone); Reveal(); }
                else lurkUntil = Time.time + 5f;
            }
        }

        void Reveal()
        {
            SetState(State.Revealing);
            agent.isStopped = true;
            lastKnown = target.Head.position;
            shifter.ShiftTo(0);
        }

        void UpdateRevealing()
        {
            if (target == null) { Search(); return; }
            Face(target.Head.position, 540f);
            if (shifter.IsShifting || stateTime < 0.2f) return;
            StartHunt();   // (the shriek plays as it goes from revealing to hunting)
        }

        void StartHunt()
        {
            SetState(State.Hunting);
            unseen = 0f;
            unreachable = 0f;
            repathAt = 0f;
            retargetAt = Time.time + 0.5f;
            agent.isStopped = false;
        }

        void UpdateHunting()
        {
            // Twice a second it checks whether someone else it can see is clearly closer.
            if (Time.time >= retargetAt)
            {
                retargetAt = Time.time + 0.5f;
                var seen = Nearest(true, 14f);
                if (seen != null && seen != target && (target == null || !CanSee(target) || FlatDistance(seen) + switchMargin < FlatDistance(target)))
                {
                    SetTarget(seen);
                    unseen = 0f;
                }
            }
            if (target == null) { Search(); return; }
            if (!target.IsCatchable) { SetTarget(null); Search(); return; }   // they reached the safe room (or were just caught)

            bool sees = CanSee(target);
            if (sees) { unseen = 0f; lastKnown = target.Head.position; }
            else unseen += Time.deltaTime;

            // Anyone within its claws is caught, not only the one it's after (but never through a wall).
            foreach (var t in targets)
            {
                if (!t.IsCatchable) continue;
                Vector3 to = t.Head.position - transform.position;
                if (new Vector2(to.x, to.z).magnitude < catchDistance && to.y < reach && CanGrab(t)) { SetTarget(t); Catch(); return; }
            }

            Vector3 toTarget = target.Head.position - transform.position;
            float flat = new Vector2(toTarget.x, toTarget.z).magnitude;
            if (Time.time >= repathAt)
            {
                repathAt = Time.time + 0.2f;
                agent.SetDestination(NavPoint(sees || unseen < 1.5f ? target.Head.position + Vector3.down * 0.85f : lastKnown));
            }
            // Each slap of its hands throws it forward, then it slows until the next.
            agent.speed = huntSpeed * ModFlags.MonsterSpeed * (1f - surge * 0.4f + surge * pull);

            bool blocked = (agent.hasPath && agent.pathStatus != NavMeshPathStatus.PathComplete) || (sees && flat < 1.6f && toTarget.y >= reach);
            unreachable = blocked ? unreachable + Time.deltaTime : Mathf.Max(0f, unreachable - Time.deltaTime);
            if (unreachable > giveUpTime) { Relocate(); return; }
            if (unseen > loseSightTime) Search();
        }

        void Search()
        {
            SetState(State.Searching);
            agent.isStopped = false;
            agent.speed = huntSpeed * ModFlags.MonsterSpeed * 0.7f;
            agent.SetDestination(NavPoint(lastKnown));
        }

        void UpdateSearching()
        {
            var seen = Nearest(true, 12f);
            if (seen != null) { SetTarget(seen); StartHunt(); return; }
            if (!agent.pathPending && agent.remainingDistance < 0.7f)
            {
                // Look around where it lost them.
                if (Random.value < Time.deltaTime * 0.8f) turnDirection = -turnDirection;
                transform.Rotate(0f, turnDirection * 70f * Time.deltaTime, 0f);
                if (stateTime > 4f) Relocate();
            }
            if (stateTime > 20f) Relocate();
        }

        void Relocate()
        {
            SetTarget(null);
            SetState(State.Relocating);
            agent.isStopped = false;
            agent.speed = huntSpeed * ModFlags.MonsterSpeed * 0.8f;
            agent.SetDestination(FindHidingSpot());
        }

        void UpdateRelocating()
        {
            var seen = Nearest(true, 4f);
            if (seen != null) { SetTarget(seen); StartHunt(); return; }
            if (agent.pathPending) return;
            if (agent.remainingDistance < 0.5f || stateTime > 25f)
            {
                agent.isStopped = true;
                shifter.ShiftTo(Random.Range(1, shifter.FormCount));
                EnterLurk(2.5f);
            }
        }

        void Catch()
        {
            var caught = target;
            SetState(State.Catching);   // lunges and screams
            agent.isStopped = true;
            // Solo, it hides while your view is black. In a room the others can see it, so it slinks off after catchHold.
            caught.Catch(NetState.Online ? null : (System.Action)WhilePlayerIsOut);
        }

        // Solo: the view is black and you're back at the start, so it can vanish and hide somewhere new.
        void WhilePlayerIsOut()
        {
            if (!authority) return;
            if (NetState.Online) { Relocate(); return; }   // a room started while you were out: others could see it vanish
            agent.Warp(FindHidingSpot());
            transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
            shifter.SetForm(Random.Range(1, shifter.FormCount));
            EnterLurk(6f);
        }

        // ------------------------------------------------------------------ showing a state decided elsewhere

        /// <summary>Shows a state the host's monster is in (in someone else's room). effects plays its shriek, lunge and scream.</summary>
        public void ShowRemoteState(State next, Transform look, bool effects)
        {
            var previous = state;
            state = next;
            stateTime = 0f;
            Present(previous, next, look, effects);
            StateChanged?.Invoke(next);
        }

        /// <summary>Points its stare at whoever the host's monster is after.</summary>
        public void ShowRemoteTarget(Transform look)
        {
            if (body != null) body.lookTarget = Staring(state) ? look : null;
        }

        static bool Staring(State s) => s == State.Revealing || s == State.Hunting || s == State.Catching;

        // Everything you see and hear that follows from a change of state, on every machine.
        void Present(State previous, State next, Transform look, bool effects)
        {
            if (body != null)
            {
                body.lookTarget = Staring(next) ? look : null;
                body.agitation = next == State.Hunting || next == State.Catching ? 1f : next == State.Relocating ? 0.3f : 0.65f;
            }
            if (!effects) return;
            if (previous == State.Revealing && next == State.Hunting && voiceSource != null && shriek != null) voiceSource.PlayOneShot(shriek);
            if (next == State.Catching)
            {
                if (body != null && look != null) body.Lunge(look.position);
                if (voiceSource != null && scream != null) voiceSource.PlayOneShot(scream);
            }
        }

        // ------------------------------------------------------------------ senses

        // Your own hands on this machine. In someone else's room they reach the host's monster over the network instead.
        void OnLocalHand(bool isLeft, Vector3 point, float handSpeed)
        {
            if (!authority) return;
            IHuntTarget who = NetState.Online ? NetworkPlayer.Local : solo;
            Hear(point, handSpeed, who);
        }

        // Another player's hands, heard by the host.
        void OnRemoteHand(NetworkPlayer who, Vector3 point, float handSpeed)
        {
            if (authority) Hear(point, handSpeed, who);
        }

        void Hear(Vector3 point, float handSpeed, IHuntTarget who)
        {
            if (!isActiveAndEnabled || who == null || !who.IsCatchable) return;   // switched off (say for a cutscene), or they're out
            if (state == State.Catching || state == State.Revealing) return;
            if (state == State.Lurking && TouchingMe(point)) { SetTarget(who); Reveal(); return; }   // they touched the "barrel"
            float range = Mathf.Min(maxHearing, handSpeed * hearingPerSpeed);
            if ((point - transform.position).sqrMagnitude > range * range) return;
            lastKnown = point;
            if (state == State.Lurking) { if (Time.time >= graceUntil && !shifter.IsShifting) { SetTarget(who); Reveal(); } }
            else if (state == State.Searching || state == State.Relocating) { SetTarget(who); StartHunt(); unseen = 1.6f; }
        }

        bool TouchingMe(Vector3 point)
        {
            foreach (var c in GetComponentsInChildren<Collider>())
                if (c.enabled && c.bounds.SqrDistance(point) < 0.03f) return true;
            return false;
        }

        bool CanSee(IHuntTarget t)
        {
            Vector3 eye = transform.position + Vector3.up * 1.45f;
            return !Physics.Linecast(eye, t.Head.position, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        }

        // Nothing solid between its chest and their head.
        bool CanGrab(IHuntTarget t)
        {
            Vector3 chest = transform.position + Vector3.up * 0.9f;
            return !Physics.Linecast(chest, t.Head.position, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        }

        float FlatDistance(IHuntTarget t)
        {
            Vector3 d = t.Head.position - transform.position;
            d.y = 0f;
            return d.magnitude;
        }

        // The closest catchable target within maxFlat metres (and in sight, if mustSee).
        IHuntTarget Nearest(bool mustSee, float maxFlat)
        {
            IHuntTarget best = null;
            float bestDistance = maxFlat;
            foreach (var t in targets)
            {
                if (!t.IsCatchable) continue;
                float d = FlatDistance(t);
                if (d < bestDistance && (!mustSee || CanSee(t))) { best = t; bestDistance = d; }
            }
            return best;
        }

        static Vector3 NavPoint(Vector3 near)
        {
            return NavMesh.SamplePosition(near, out NavMeshHit hit, 2.5f, NavMesh.AllAreas) ? hit.position : near;
        }

        void Face(Vector3 point, float degreesPerSecond)
        {
            Vector3 d = point - transform.position;
            d.y = 0f;
            if (d.sqrMagnitude < 1e-4f) return;
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(d), degreesPerSecond * Time.deltaTime);
        }

        // ------------------------------------------------------------------ hiding spots

        void CacheNavMesh()
        {
            var tri = NavMesh.CalculateTriangulation();
            navVertices = tri.vertices;
            navIndices = tri.indices;
            navAreas = new float[navIndices.Length / 3];
            navTotalArea = 0f;
            for (int i = 0; i < navAreas.Length; i++)
            {
                Vector3 a = navVertices[navIndices[i * 3]], b = navVertices[navIndices[i * 3 + 1]], c = navVertices[navIndices[i * 3 + 2]];
                navTotalArea += Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                navAreas[i] = navTotalArea;
            }
        }

        Vector3 RandomNavPoint()
        {
            float pick = Random.value * navTotalArea;
            int i = System.Array.BinarySearch(navAreas, pick);
            if (i < 0) i = ~i;
            i = Mathf.Clamp(i, 0, navAreas.Length - 1);
            Vector3 a = navVertices[navIndices[i * 3]], b = navVertices[navIndices[i * 3 + 1]], c = navVertices[navIndices[i * 3 + 2]];
            float u = Random.value, v = Random.value;
            if (u + v > 1f) { u = 1f - u; v = 1f - v; }
            return a + (b - a) * u + (c - a) * v;
        }

        // Somewhere out of everyone's way and preferably out of their sight, away from doorways and walls.
        Vector3 FindHidingSpot()
        {
            if (navTotalArea <= 0f) return transform.position;
            if (targets.Count == 0) GatherTargets();
            Vector3 best = transform.position;
            float bestScore = float.MinValue;
            for (int i = 0; i < 40; i++)
            {
                Vector3 p = RandomNavPoint();
                if (p.y > homeHeight + maxHideHeight) continue;
                float nearest = float.MaxValue;
                bool hidden = true;
                foreach (var t in targets)
                {
                    Vector3 eye = t.Head.position;
                    nearest = Mathf.Min(nearest, Vector3.Distance(new Vector3(p.x, eye.y, p.z), eye));
                    if (!Physics.Linecast(eye, p + Vector3.up * 0.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) hidden = false;
                }
                float score = Mathf.Min(nearest, hideAwayDistance * 1.5f);
                if (nearest < hideAwayDistance) score -= 20f;
                if (hidden) score += 4f;   // out of everyone's sight
                if (NavMesh.FindClosestEdge(p, out NavMeshHit edge, NavMesh.AllAreas) && edge.distance < 0.45f) score -= 6f;
                if (score > bestScore) { bestScore = score; best = p; }
            }
            return best;
        }

        // ------------------------------------------------------------------ sounds

        void OnShiftStarted(int form)
        {
            if (voiceSource != null && shiftSound != null) voiceSource.PlayOneShot(shiftSound, 0.9f);
        }

        void OnOwnHand(bool isLeft, Vector3 point)
        {
            if (!isActiveAndEnabled) return;
            pull = 1f;
            if (voiceSource != null && slapSound != null && state != State.Lurking)
                voiceSource.PlayOneShot(slapSound, Mathf.Lerp(0.35f, 0.8f, Mathf.Clamp01((body != null ? body.Speed : 0f) / huntSpeed)));
        }

        void UpdateBreath()
        {
            if (breathSource == null) return;
            float level = !shifter.IsRevealed ? 0f : state == State.Hunting || state == State.Catching ? 1f : state == State.Relocating ? 0.35f : 0.6f;
            breathSource.volume = Mathf.MoveTowards(breathSource.volume, level, Time.deltaTime * 0.8f);
            if (breathSource.volume > 0.001f && !breathSource.isPlaying) breathSource.Play();
            else if (breathSource.volume <= 0.001f && breathSource.isPlaying) breathSource.Stop();
        }
    }
}
