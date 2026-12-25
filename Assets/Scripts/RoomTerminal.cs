using UnityEngine;
using UnityEngine.InputSystem;

namespace Breakthrough
{
    /// <summary>
    /// The wall terminal for online rooms: an LED screen, a keypad for room codes and five big buttons
    /// (PUBLIC, PRIVATE, JOIN, LEAVE, and MONSTER to play as the shapeshifter). In a headset you press keys by touching them with either hand; without one,
    /// look at a key and click (or press E). The face looks along -Z, like a Quad: you face it looking along +Z, and its
    /// local X and Y are your right and up.
    /// </summary>
    [DisallowMultipleComponent]
    public class RoomTerminal : MonoBehaviour
    {
        public enum KeyAction { Type, Delete, Clear, Public, Private, Join, Leave, Monster }

        [System.Serializable]
        public struct Key
        {
            public KeyAction action;
            [Tooltip("The character it types (Type keys only).")]
            public char character;
            [Tooltip("Middle of the key on the face, in this object's local X and Y, in metres.")]
            public Vector2 center;
            public Vector2 size;
            [Tooltip("A physical button that dips when pressed (optional).")]
            public Renderer cap;
        }

        [SerializeField] Key[] keys;
        [Tooltip("Local Z of the face the keys are printed on (the face looks along -Z).")]
        [SerializeField] float faceZ = -0.07f;
        [SerializeField] ArmLocomotion player;

        [Header("Screen")]
        [SerializeField] Renderer screen;
        [SerializeField] int columns = 20;
        [SerializeField] int rows = 3;
        [Tooltip("Texels per LED dot.")]
        [SerializeField] int dotTexels = 4;
        [SerializeField] Color32 litColor = new Color32(255, 160, 40, 255);
        [SerializeField] Color32 unlitColor = new Color32(26, 15, 6, 255);

        [Header("Feedback")]
        [Tooltip("Four thin glowing bars that frame the key being pressed (or looked at, without a headset).")]
        [SerializeField] Renderer[] frame = new Renderer[4];
        [SerializeField] float frameThickness = 0.003f;
        [SerializeField] Color frameGlow = new Color(1f, 0.55f, 0.12f);
        [SerializeField] float capTravel = 0.008f;
        [SerializeField] AudioSource speaker;
        [SerializeField] AudioClip beep, buzz;

        [Header("Without a headset")]
        [SerializeField] float desktopReach = 2.5f;

        const int MaxCodeLength = 8;
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");

        RoomManager rooms;
        string typed = "", note = "", shown;
        float noteUntil, pressedUntil;
        int pressedKey = -1, aimedKey = -1;
        float[] readyAt;
        Vector3[] capRest;
        Color[] capGlow;
        Texture2D screenTexture;
        Color32[] pixels;
        MaterialPropertyBlock block;
        bool cursorWasLocked;

        /// <summary>The room code typed so far.</summary>
        public string Typed => typed;
        /// <summary>What the screen shows, one line per row.</summary>
        public string ScreenText => shown;
        public int KeyCount => keys.Length;

        void Start()
        {
            rooms = RoomManager.Instance != null ? RoomManager.Instance : FindAnyObjectByType<RoomManager>();
            if (player == null) player = FindAnyObjectByType<ArmLocomotion>();
            if (player != null) player.HandTouched += OnHandTouched;
            block = new MaterialPropertyBlock();
            readyAt = new float[keys.Length];
            capRest = new Vector3[keys.Length];
            capGlow = new Color[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                if (keys[i].cap == null) continue;
                capRest[i] = keys[i].cap.transform.localPosition;
                capGlow[i] = keys[i].cap.sharedMaterial.GetColor(EmissionId);
            }
            int w = (columns * DotMatrixFont.Advance + 3) * dotTexels, h = (rows * DotMatrixFont.LineAdvance + 2) * dotTexels;
            screenTexture = new Texture2D(w, h, TextureFormat.RGBA32, true) { name = "Terminal Screen", filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp, anisoLevel = 4 };
            pixels = new Color32[w * h];
            ShowFrame(-1, false);
            Redraw();
        }

        void OnDestroy()
        {
            if (player != null) player.HandTouched -= OnHandTouched;
            if (screenTexture != null) Destroy(screenTexture);
        }

        void Update()
        {
            aimedKey = -1;
            if (player != null && !player.UsingHeadset)
            {
                var eye = player.Head;
                if (Physics.Raycast(eye.position, eye.forward, out RaycastHit hit, desktopReach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                    && hit.collider.transform.IsChildOf(transform))
                    aimedKey = KeyAt(transform.InverseTransformPoint(hit.point));
                var keyboard = Keyboard.current;
                var mouse = Mouse.current;
                bool click = (mouse != null && mouse.leftButton.wasPressedThisFrame && cursorWasLocked) || (keyboard != null && keyboard.eKey.wasPressedThisFrame);
                if (click && aimedKey >= 0) Press(aimedKey);
            }
            cursorWasLocked = Cursor.lockState == CursorLockMode.Locked;
            Animate();
            Redraw();
        }

        // ------------------------------------------------------------------ pressing keys

        void OnHandTouched(bool isLeft, Vector3 point, Collider touched)
        {
            if (touched == null || !touched.transform.IsChildOf(transform)) return;
            int k = KeyAt(transform.InverseTransformPoint(point));
            if (k >= 0) Press(k);
        }

        /// <summary>The key under a point on the face (in this object's space), or -1.</summary>
        public int KeyAt(Vector3 local)
        {
            if (local.z > faceZ + 0.02f) return -1;   // the sides and back of the box aren't keys
            for (int i = 0; i < keys.Length; i++)
            {
                Vector2 d = new Vector2(local.x, local.y) - keys[i].center;
                if (Mathf.Abs(d.x) <= keys[i].size.x * 0.5f && Mathf.Abs(d.y) <= keys[i].size.y * 0.5f) return i;
            }
            return -1;
        }

        /// <summary>Presses a key, as if touched.</summary>
        public void Press(int index)
        {
            if (index < 0 || index >= keys.Length || Time.time < readyAt[index]) return;
            readyAt[index] = Time.time + 0.25f;
            pressedKey = index;
            pressedUntil = Time.time + 0.18f;
            var key = keys[index];
            bool ok = true;
            bool roomsBusy = rooms == null || rooms.Current == RoomManager.Phase.Connecting || rooms.Current == RoomManager.Phase.Leaving;
            switch (key.action)
            {
                case KeyAction.Type:
                    if (typed.Length < MaxCodeLength) typed += char.ToUpperInvariant(key.character);
                    else ok = false;
                    break;
                case KeyAction.Delete:
                    ok = typed.Length > 0;
                    if (ok) typed = typed.Substring(0, typed.Length - 1);
                    break;
                case KeyAction.Clear:
                    ok = typed.Length > 0;
                    typed = "";
                    break;
                case KeyAction.Public:
                    if (roomsBusy) { ok = false; Note("PLEASE WAIT"); }
                    else rooms.QuickPlay();
                    break;
                case KeyAction.Private:
                    if (roomsBusy) { ok = false; Note("PLEASE WAIT"); }
                    else rooms.CreatePrivate();
                    break;
                case KeyAction.Join:
                    if (roomsBusy) { ok = false; Note("PLEASE WAIT"); }
                    else if (typed.Length == 0) { ok = false; Note("TYPE A CODE FIRST"); }
                    else { rooms.JoinByCode(typed); typed = ""; }
                    break;
                case KeyAction.Leave:
                    if (rooms == null || rooms.Current != RoomManager.Phase.InRoom) { ok = false; Note("NOT IN A ROOM"); }
                    else rooms.Leave();
                    break;
                case KeyAction.Monster:
                    var monster = ShapeshifterNet.Instance;
                    if (rooms == null || rooms.Current != RoomManager.Phase.InRoom || monster == null || !monster.IsSpawned) { ok = false; Note("JOIN A ROOM FIRST"); }
                    else if (monster.HasPlayerMonster) { ok = false; Note(monster.IsLocalController ? "YOU ARE THE MONSTER" : "MONSTER IS TAKEN"); }
                    else monster.RequestControl(true);
                    break;
            }
            if (speaker != null && (ok ? beep : buzz) != null) speaker.PlayOneShot(ok ? beep : buzz);
            Redraw();
        }

        void Note(string text)
        {
            note = text;
            noteUntil = Time.time + 2.5f;
        }

        // ------------------------------------------------------------------ feedback

        void Animate()
        {
            bool pressing = Time.time < pressedUntil;
            int lit = pressing ? pressedKey : aimedKey;
            for (int i = 0; i < keys.Length; i++)
            {
                var cap = keys[i].cap;
                if (cap == null) continue;
                Vector3 rest = capRest[i], down = rest + Vector3.forward * capTravel;   // pushed in, towards the wall
                var t = cap.transform;
                t.localPosition = Vector3.MoveTowards(t.localPosition, pressing && i == pressedKey ? down : rest, Time.deltaTime * 0.15f);
                cap.GetPropertyBlock(block);
                block.SetColor(EmissionId, capGlow[i] * (i == lit ? (pressing ? 4f : 2.2f) : 1f));
                cap.SetPropertyBlock(block);
            }
            ShowFrame(lit >= 0 && keys[lit].cap == null ? lit : -1, pressing);
        }

        void ShowFrame(int index, bool pressing)
        {
            if (frame == null) return;
            foreach (var bar in frame) if (bar != null) bar.enabled = index >= 0;
            if (index < 0 || frame.Length < 4) return;
            var k = keys[index];
            float w = k.size.x, h = k.size.y, t = frameThickness, z = faceZ - 0.0015f;
            Place(frame[0], new Vector3(k.center.x, k.center.y + (h - t) * 0.5f, z), new Vector3(w, t, 1f));
            Place(frame[1], new Vector3(k.center.x, k.center.y - (h - t) * 0.5f, z), new Vector3(w, t, 1f));
            Place(frame[2], new Vector3(k.center.x - (w - t) * 0.5f, k.center.y, z), new Vector3(t, h, 1f));
            Place(frame[3], new Vector3(k.center.x + (w - t) * 0.5f, k.center.y, z), new Vector3(t, h, 1f));
            foreach (var bar in frame)
            {
                bar.GetPropertyBlock(block);
                block.SetColor(EmissionId, frameGlow * (pressing ? 5f : 1.6f));
                bar.SetPropertyBlock(block);
            }
        }

        static void Place(Renderer bar, Vector3 localPosition, Vector3 scale)
        {
            if (bar == null) return;
            bar.transform.localPosition = localPosition;
            bar.transform.localScale = scale;
        }

        // ------------------------------------------------------------------ the screen

        string[] Lines()
        {
            var phase = rooms != null ? rooms.Current : RoomManager.Phase.Offline;
            string dots = new string('.', 1 + (int)(Time.time * 2f) % 3);
            string first, second;
            switch (phase)
            {
                case RoomManager.Phase.Connecting:
                    first = rooms.Message + dots;
                    second = "PLEASE WAIT";
                    break;
                case RoomManager.Phase.InRoom:
                    first = (rooms.IsPrivate ? "PRIVATE " : "PUBLIC ") + rooms.Code;
                    second = rooms.PlayerCount + "/" + rooms.MaxPlayers + " PLAYERS" + (rooms.IsHost ? " (HOST)" : "");
                    var net = ShapeshifterNet.Instance;
                    if (net != null && net.HasPlayerMonster)
                    {
                        string who = "?";
                        foreach (var p in NetworkPlayer.All) if (p != null && p.IsSpawned && p.OwnerClientId == net.Controller) who = p.ColorName;
                        second = rooms.PlayerCount + "/" + rooms.MaxPlayers + " MONSTER:" + who;
                    }
                    break;
                case RoomManager.Phase.Leaving:
                    first = "LEAVING" + dots;
                    second = "";
                    break;
                default:
                    first = "PLAYING SOLO";
                    second = rooms != null && rooms.Message.Length > 0 ? rooms.Message : (ModPanel.TerminalHint() ?? "PICK A ROOM");
                    break;
            }
            if (Time.time < noteUntil) second = note;
            bool blink = (int)(Time.time * 2.5f) % 2 == 0;
            string third = "CODE " + typed + (typed.Length < MaxCodeLength && blink ? "_" : "");
            return new[] { first, second, third };
        }

        void Redraw()
        {
            if (screen == null || pixels == null) return;
            var lines = Lines();
            string text = string.Join("\n", lines);
            if (text == shown) return;
            shown = text;

            int w = screenTexture.width, h = screenTexture.height, d = dotTexels;
            DotMatrixFont.Fill(pixels, w, h, 0, 0, w, h, new Color32(4, 3, 2, 255));
            for (int r = 0; r < rows; r++)
            {
                string line = r < lines.Length ? lines[r] : "";
                if (line.Length > columns) line = line.Substring(0, columns);
                int top = (1 + r * DotMatrixFont.LineAdvance) * d;
                for (int c = 0; c < columns; c++)
                {
                    int left = (2 + c * DotMatrixFont.Advance) * d;
                    // Every dot of the matrix glows faintly, like a real LED panel; the letters glow fully.
                    for (int y = 0; y < DotMatrixFont.Height; y++)
                        for (int x = 0; x < DotMatrixFont.Width; x++)
                            DotMatrixFont.Dot(pixels, w, h, left + x * d, top + y * d, d - 1, unlitColor);
                    if (c < line.Length) DotMatrixFont.Draw(pixels, w, h, line[c].ToString(), left, top, d, 1, litColor);
                }
            }
            screenTexture.SetPixels32(pixels);
            screenTexture.Apply(true);
            screen.GetPropertyBlock(block);
            block.SetTexture(EmissionMapId, screenTexture);
            block.SetTexture(BaseMapId, screenTexture);
            screen.SetPropertyBlock(block);
        }
    }
}
