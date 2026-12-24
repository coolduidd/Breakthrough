using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;

namespace Breakthrough
{
    /// <summary>Switches the mod panel can flip. Everything starts off (1x).</summary>
    public static class ModFlags
    {
        public static bool GodMode, FreezeMonsters;
        public static float Jump = 1f, Gravity = 1f, Speed = 1f, MonsterSpeed = 1f, Flashlight = 1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset()
        {
            GodMode = FreezeMonsters = false;
            Jump = Gravity = Speed = MonsterSpeed = Flashlight = 1f;
        }
    }

    /// <summary>
    /// The mod menu: a tiny web server inside the game. On a phone or PC on the same Wi-Fi, open
    /// http://(the address on the lobby terminal) and type the MOD PIN shown there. Then you can spawn extra monsters,
    /// freeze them, turn on god mode, super jump, night vision, dupe props and more while you play.
    /// It starts by itself (no scene setup needed) and only answers people who know the PIN.
    /// </summary>
    public class ModPanel : MonoBehaviour
    {
        public const int FirstPort = 8977;
        const int MaxClones = 6, MaxDupes = 60;

        static ModPanel instance;
        /// <summary>True once the web server is listening.</summary>
        public static bool Running { get; private set; }
        /// <summary>Where to open the panel, as "address:port".</summary>
        public static string Address { get; private set; } = "";
        /// <summary>The four-digit PIN for this play session.</summary>
        public static string Pin { get; private set; } = "";

        readonly ConcurrentQueue<KeyValuePair<string, string>> commands = new ConcurrentQueue<KeyValuePair<string, string>>();
        readonly List<GameObject> clones = new List<GameObject>();
        readonly List<GameObject> dupes = new List<GameObject>();
        TcpListener listener;
        Thread thread;
        volatile bool serving;
        volatile string stateJson = "{\"ok\":true}";
        string lastMessage = "";
        float stateAt;
        ArmLocomotion player;
        GameObject spawnHolder;

        bool night, noFog, superLight, savedFog;
        AmbientMode savedAmbientMode;
        Color savedAmbient;
        Light nightLight, flashBeam;
        float savedRange, savedAngle;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            instance = null;
            Running = false;
            Address = "";
            Pin = "";
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (instance != null) return;
            var go = new GameObject("Mod Panel");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<ModPanel>();
        }

        /// <summary>A line for the lobby terminal (it takes turns with "PICK A ROOM"), or null.</summary>
        public static string TerminalHint()
        {
            if (!Running) return null;
            switch ((int)(Time.time / 2.5f) % 4)
            {
                case 1: return "MODS ON YOUR WIFI:";
                case 2: return Address;
                case 3: return "MOD PIN " + Pin;
                default: return null;
            }
        }

        ArmLocomotion Player
        {
            get
            {
                if (player == null) player = FindAnyObjectByType<ArmLocomotion>();
                return player;
            }
        }

        static ShapeshifterHunter MainMonster()
        {
            var net = ShapeshifterNet.Instance;
            return net != null ? net.GetComponent<ShapeshifterHunter>() : null;
        }

        // ------------------------------------------------------------------ web server

        void Start()
        {
            Pin = UnityEngine.Random.Range(1000, 10000).ToString(CultureInfo.InvariantCulture);
            string ip = LocalAddress();
            for (int p = FirstPort; p < FirstPort + 6 && listener == null; p++)
            {
                try
                {
                    var l = new TcpListener(IPAddress.Any, p);
                    l.Start();
                    listener = l;
                    Address = ip + ":" + p;
                }
                catch (Exception) { }
            }
            if (listener == null)
            {
                Debug.LogWarning("Mod panel: no free port, mods are off this time.");
                return;
            }
            serving = true;
            Running = true;
            thread = new Thread(Serve) { IsBackground = true, Name = "Mod Panel" };
            thread.Start();
            Debug.Log("Mod panel: open http://" + Address + " on the same Wi-Fi, PIN " + Pin);
        }

        void OnDestroy()
        {
            StopServer();
            if (instance == this) instance = null;
        }

        void OnApplicationQuit() => StopServer();

        void StopServer()
        {
            serving = false;
            Running = false;
            try { if (listener != null) listener.Stop(); } catch (Exception) { }
            listener = null;
        }

        // The address other devices on the Wi-Fi can reach. Connecting a UDP socket sends nothing; it only picks the route.
        static string LocalAddress()
        {
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect("10.255.255.255", 1);
                    var ep = s.LocalEndPoint as IPEndPoint;
                    if (ep != null && !IPAddress.IsLoopback(ep.Address) && !ep.Address.Equals(IPAddress.Any)) return ep.Address.ToString();
                }
            }
            catch (Exception) { }
            try
            {
                foreach (var a in Dns.GetHostAddresses(Dns.GetHostName()))
                    if (a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)) return a.ToString();
            }
            catch (Exception) { }
            return "127.0.0.1";
        }

        void Serve()
        {
            var l = listener;
            while (serving && l != null)
            {
                TcpClient client;
                try { client = l.AcceptTcpClient(); }
                catch (Exception)
                {
                    if (!serving) return;
                    Thread.Sleep(50);
                    continue;
                }
                ThreadPool.QueueUserWorkItem(_ => Handle(client));
            }
        }

        void Handle(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 3000;
                    client.SendTimeout = 3000;
                    var stream = client.GetStream();
                    string request = ReadRequest(stream);
                    if (request == null) return;
                    int a = request.IndexOf(' ');
                    int b = a < 0 ? -1 : request.IndexOf(' ', a + 1);
                    if (b < 0) return;
                    string target = request.Substring(a + 1, b - a - 1), path = target, query = "";
                    int q = target.IndexOf('?');
                    if (q >= 0) { path = target.Substring(0, q); query = target.Substring(q + 1); }

                    if (path == "/" || path == "/index.html")
                    {
                        Send(stream, 200, "text/html; charset=utf-8", PageHtml);
                        return;
                    }
                    if (path == "/api")
                    {
                        var args = ParseQuery(query);
                        string pin, cmd, value;
                        args.TryGetValue("pin", out pin);
                        if (pin != Pin)
                        {
                            Thread.Sleep(300);   // slows down guessing
                            Send(stream, 403, "application/json", "{\"ok\":false,\"err\":\"WRONG PIN\"}");
                            return;
                        }
                        if (args.TryGetValue("cmd", out cmd) && !string.IsNullOrEmpty(cmd))
                        {
                            args.TryGetValue("v", out value);
                            commands.Enqueue(new KeyValuePair<string, string>(cmd, value ?? ""));
                        }
                        Send(stream, 200, "application/json", stateJson);
                        return;
                    }
                    Send(stream, 404, "text/plain", "not found");
                }
            }
            catch (Exception) { }
        }

        static string ReadRequest(NetworkStream stream)
        {
            var buffer = new byte[4096];
            var text = new StringBuilder();
            while (text.Length < 16384)
            {
                int n = stream.Read(buffer, 0, buffer.Length);
                if (n <= 0) break;
                text.Append(Encoding.ASCII.GetString(buffer, 0, n));
                if (text.ToString().Contains("\r\n\r\n")) break;
            }
            return text.Length > 0 ? text.ToString() : null;
        }

        static void Send(NetworkStream stream, int code, string type, string body)
        {
            byte[] data = Encoding.UTF8.GetBytes(body);
            string status = code == 200 ? "200 OK" : code == 403 ? "403 Forbidden" : "404 Not Found";
            string head = "HTTP/1.1 " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + data.Length +
                          "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            stream.Write(h, 0, h.Length);
            stream.Write(data, 0, data.Length);
            stream.Flush();
        }

        static Dictionary<string, string> ParseQuery(string query)
        {
            var d = new Dictionary<string, string>();
            foreach (var part in query.Split('&'))
            {
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                string k = eq < 0 ? part : part.Substring(0, eq);
                string v = eq < 0 ? "" : part.Substring(eq + 1);
                try { d[Uri.UnescapeDataString(k.Replace('+', ' '))] = Uri.UnescapeDataString(v.Replace('+', ' ')); }
                catch (Exception) { }
            }
            return d;
        }

        // ------------------------------------------------------------------ the game side (main thread)

        void Update()
        {
            KeyValuePair<string, string> c;
            while (commands.TryDequeue(out c))
            {
                try { lastMessage = Run(c.Key, c.Value); }
                catch (Exception e)
                {
                    lastMessage = "THAT MOD FAILED";
                    Debug.LogException(e);
                }
            }
            if (clones.Count > 0 && NetState.Online)
            {
                RemoveClones();
                lastMessage = "EXTRA MONSTERS LEFT (YOU JOINED A ROOM)";
            }
            clones.RemoveAll(g => g == null);
            dupes.RemoveAll(g => g == null);
            if (night && nightLight == null) MakeNightLight();
            if (Time.unscaledTime >= stateAt)
            {
                stateAt = Time.unscaledTime + 0.25f;
                stateJson = BuildState();
            }
        }

        void OnGUI()
        {
            if (!Running) return;
            GUI.color = new Color(1f, 0.65f, 0.25f, 0.8f);
            GUI.Label(new Rect(10f, Screen.height - 26f, 700f, 22f), "MOD MENU: http://" + Address + "   PIN " + Pin);
        }

        string Run(string cmd, string v)
        {
            bool on = v == "1" || v == "true";
            switch (cmd)
            {
                case "god": ModFlags.GodMode = on; return on ? "GOD MODE ON: NOTHING CAN CATCH YOU" : "GOD MODE OFF";
                case "freeze": ModFlags.FreezeMonsters = on; return on ? "MONSTERS FROZEN" : "MONSTERS CAN MOVE AGAIN";
                case "jump": ModFlags.Jump = Num(v, 0.5f, 4f); return "SUPER JUMP " + F1(ModFlags.Jump) + "X";
                case "gravity": ModFlags.Gravity = Num(v, 0.1f, 2f); return "GRAVITY " + F1(ModFlags.Gravity) + "X";
                case "speed": ModFlags.Speed = Num(v, 0.5f, 4f); return "WALK SPEED " + F1(ModFlags.Speed) + "X";
                case "mspeed": ModFlags.MonsterSpeed = Num(v, 0.2f, 3f); return "MONSTER SPEED " + F1(ModFlags.MonsterSpeed) + "X";
                case "night": SetNight(on); return on ? "NIGHT VISION ON" : "NIGHT VISION OFF";
                case "nofog": SetNoFog(on); return on ? "FOG OFF" : "FOG BACK ON";
                case "flash": SetSuperLight(on); return on ? "SUPER FLASHLIGHT ON" : "NORMAL FLASHLIGHT";
                case "spawn": return SpawnMonster();
                case "despawn":
                {
                    int n = clones.Count;
                    RemoveClones();
                    return n > 0 ? "REMOVED " + n + " EXTRA MONSTERS" : "NO EXTRA MONSTERS";
                }
                case "hunt": return HuntNow();
                case "bring": return BringMonsters();
                case "safe":
                    if (Player == null) return "NO PLAYER";
                    Player.Respawn();
                    return "BACK IN THE SAFE ROOM";
                case "tomonster": return GoToMonster();
                case "dupe": return Dupe();
                case "cleardupes":
                {
                    int n = dupes.Count;
                    foreach (var d in dupes) if (d != null) Destroy(d);
                    dupes.Clear();
                    return n > 0 ? "CLEARED " + n + " DUPES" : "NO DUPES";
                }
                case "reset":
                    ModFlags.Reset();
                    SetNight(false);
                    SetNoFog(false);
                    SetSuperLight(false);
                    RemoveClones();
                    return "ALL MODS OFF";
                default: return "UNKNOWN MOD";
            }
        }

        static float Num(string v, float min, float max)
        {
            float f;
            if (!float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f)) f = 1f;
            return Mathf.Clamp(f, min, max);
        }

        static string F1(float f) => f.ToString("0.0", CultureInfo.InvariantCulture);

        // ------------------------------------------------------------------ monsters

        string SpawnMonster()
        {
            if (NetState.Online) return "SPAWNING ONLY WORKS IN SOLO (LEAVE THE ROOM FIRST)";
            if (clones.Count >= MaxClones) return "THAT'S THE MAX (" + MaxClones + " EXTRA MONSTERS)";
            var main = MainMonster();
            var p = Player;
            if (main == null || p == null) return "NO MONSTER TO COPY";
            Vector3 spot;
            if (!FindSpawnSpot(p.Head.position, main.transform.position, out spot)) return "NO ROOM TO SPAWN ONE";

            // Copy it under a switched-off holder so none of its scripts wake up before the online parts are removed.
            if (spawnHolder == null)
            {
                spawnHolder = new GameObject("Mod Spawn Holder");
                spawnHolder.SetActive(false);
            }
            var clone = Instantiate(main.gameObject, spot, main.transform.rotation, spawnHolder.transform);
            foreach (var nb in clone.GetComponentsInChildren<NetworkBehaviour>(true)) DestroyImmediate(nb);
            foreach (var no in clone.GetComponentsInChildren<NetworkObject>(true)) DestroyImmediate(no);
            clone.name = "Extra Monster " + (clones.Count + 1);
            clone.transform.SetParent(null, true);   // now it wakes up and starts lurking
            var agent = clone.GetComponent<NavMeshAgent>();
            if (agent != null && agent.isActiveAndEnabled) agent.Warp(spot);
            clones.Add(clone);
            return "SPAWNED A MONSTER (" + clones.Count + " EXTRA)";
        }

        static bool FindSpawnSpot(Vector3 head, Vector3 home, out Vector3 spot)
        {
            for (int i = 0; i < 40; i++)
            {
                Vector2 r = UnityEngine.Random.insideUnitCircle.normalized * UnityEngine.Random.Range(5f, 12f);
                var guess = new Vector3(head.x + r.x, home.y, head.z + r.y);
                NavMeshHit hit;
                if (!NavMesh.SamplePosition(guess, out hit, 3f, NavMesh.AllAreas)) continue;
                if (SafeZone.Contains(hit.position + Vector3.up)) continue;
                if ((hit.position - head).sqrMagnitude < 16f) continue;
                spot = hit.position;
                return true;
            }
            NavMeshHit near;
            if (NavMesh.SamplePosition(home, out near, 6f, NavMesh.AllAreas))
            {
                spot = near.position;
                return true;
            }
            spot = home;
            return false;
        }

        void RemoveClones()
        {
            foreach (var g in clones) if (g != null) Destroy(g);
            clones.Clear();
        }

        IEnumerable<ShapeshifterHunter> ControllableMonsters()
        {
            var main = MainMonster();
            if (main != null && main.HasAuthority) yield return main;
            foreach (var g in clones)
            {
                if (g == null) continue;
                var h = g.GetComponent<ShapeshifterHunter>();
                if (h != null) yield return h;
            }
        }

        string HuntNow()
        {
            if (ModFlags.GodMode) return "TURN OFF GOD MODE FIRST (IT CAN'T SEE YOU)";
            int n = 0;
            foreach (var h in ControllableMonsters()) if (h.ModHuntNow()) n++;
            return n > 0 ? "RUN!!! " + n + (n == 1 ? " MONSTER IS" : " MONSTERS ARE") + " COMING" : NetState.Online ? "ONLY THE HOST CAN DO THAT" : "NOBODY TO HUNT (ARE YOU IN THE SAFE ROOM?)";
        }

        string BringMonsters()
        {
            var p = Player;
            if (p == null) return "NO PLAYER";
            Vector3 forward = Vector3.ProjectOnPlane(p.Head.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            forward.Normalize();
            int n = 0;
            foreach (var h in ControllableMonsters())
            {
                Vector3 guess = p.Head.position + forward * (2.5f + n * 1.2f) + Vector3.down * 0.9f;
                NavMeshHit hit;
                if (!NavMesh.SamplePosition(guess, out hit, 6f, NavMesh.AllAreas)) continue;
                h.ModWarp(hit.position);
                n++;
            }
            return n > 0 ? "BROUGHT " + n + (n == 1 ? " MONSTER" : " MONSTERS") + " TO YOU" : NetState.Online ? "ONLY THE HOST CAN DO THAT" : "NO MONSTER CAN GET THERE";
        }

        string GoToMonster()
        {
            var p = Player;
            var main = MainMonster();
            if (p == null || main == null) return "NO MONSTER FOUND";
            Vector3 m = main.transform.position;
            Vector3 away = Vector3.ProjectOnPlane(p.Head.position - m, Vector3.up);
            if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
            away.Normalize();
            NavMeshHit hit;
            Vector3 floor = NavMesh.SamplePosition(m + away * 3f, out hit, 4f, NavMesh.AllAreas) ? hit.position : m + away * 3f;
            Vector3 look = m - floor;
            float yaw = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
            p.Teleport(floor + Vector3.up * 1.0f, yaw);
            return "TELEPORTED NEXT TO THE MONSTER... GOOD LUCK";
        }

        // ------------------------------------------------------------------ dupe

        string Dupe()
        {
            var p = Player;
            if (p == null) return "NO PLAYER";
            Transform aim = p.Head;
            if (p.UsingHeadset)
            {
                var light = FindAnyObjectByType<Flashlight>();
                if (light != null) aim = light.transform;
            }
            RaycastHit hit;
            if (!Physics.Raycast(aim.position, aim.forward, out hit, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return "POINT AT SOMETHING FIRST";
            Transform t = hit.collider.transform;
            if (t.GetComponentInParent<ArmLocomotion>() != null || t.GetComponentInParent<ShapeshifterHunter>() != null ||
                t.GetComponentInParent<NetworkObject>() != null || t.GetComponentInParent<RoomTerminal>() != null)
                return "CAN'T DUPE THAT";
            while (t.parent != null && Size(t.parent) < 2.2f) t = t.parent;
            float size = Size(t);
            if (size <= 0.01f) return "CAN'T DUPE THAT";
            if (size > 2.5f) return "TOO BIG TO DUPE, POINT AT A PROP";
            if (dupes.Count >= MaxDupes) return "TOO MANY DUPES, CLEAR SOME FIRST";
            Vector3 side = Vector3.Cross(Vector3.up, aim.forward);
            if (side.sqrMagnitude < 0.0001f) side = Vector3.right;
            side.Normalize();
            var copy = Instantiate(t.gameObject, t.position + side * (size + 0.1f), t.rotation, t.parent);
            copy.name = t.gameObject.name + " (dupe)";
            dupes.Add(copy);
            return "DUPED " + t.gameObject.name.ToUpperInvariant() + " (" + dupes.Count + " DUPES)";
        }

        static float Size(Transform t)
        {
            var renderers = t.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) return 0f;
            Bounds b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
            return Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
        }

        // ------------------------------------------------------------------ world

        void SetNight(bool on)
        {
            if (on == night) return;
            night = on;
            if (on)
            {
                savedAmbientMode = RenderSettings.ambientMode;
                savedAmbient = RenderSettings.ambientLight;
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.42f, 0.55f, 0.42f);
                MakeNightLight();
            }
            else
            {
                RenderSettings.ambientMode = savedAmbientMode;
                RenderSettings.ambientLight = savedAmbient;
                if (nightLight != null) Destroy(nightLight.gameObject);
                nightLight = null;
            }
        }

        void MakeNightLight()
        {
            var p = Player;
            if (p == null || p.Head == null) return;
            var go = new GameObject("Mod Night Vision");
            go.transform.SetParent(p.Head, false);
            go.transform.localPosition = new Vector3(0f, 0.3f, 0f);
            nightLight = go.AddComponent<Light>();
            nightLight.type = UnityEngine.LightType.Point;
            nightLight.range = 14f;
            nightLight.intensity = 2.5f;
            nightLight.color = new Color(0.75f, 1f, 0.75f);
            nightLight.shadows = UnityEngine.LightShadows.None;
        }

        void SetNoFog(bool on)
        {
            if (on == noFog) return;
            noFog = on;
            if (on)
            {
                savedFog = RenderSettings.fog;
                RenderSettings.fog = false;
            }
            else RenderSettings.fog = savedFog;
        }

        void SetSuperLight(bool on)
        {
            if (on == superLight) return;
            superLight = on;
            if (on)
            {
                ModFlags.Flashlight = 3f;
                var torch = FindAnyObjectByType<Flashlight>();
                flashBeam = torch != null ? torch.GetComponent<Light>() : null;
                if (flashBeam != null)
                {
                    savedRange = flashBeam.range;
                    savedAngle = flashBeam.spotAngle;
                    flashBeam.range = savedRange * 2.5f;
                    flashBeam.spotAngle = Mathf.Min(150f, savedAngle * 1.5f);
                    torch.SetOn(true);
                }
            }
            else
            {
                ModFlags.Flashlight = 1f;
                if (flashBeam != null)
                {
                    flashBeam.range = savedRange;
                    flashBeam.spotAngle = savedAngle;
                }
                flashBeam = null;
            }
        }

        // ------------------------------------------------------------------ what the panel shows

        string BuildState()
        {
            var p = Player;
            var rooms = RoomManager.Instance;
            var catcher = p != null ? p.GetComponent<PlayerCatch>() : null;
            var s = new StringBuilder(640);
            s.Append("{\"ok\":true,\"mode\":\"").Append(!NetState.Online ? "SOLO" : NetState.HasAuthority ? "HOST" : "GUEST").Append('"');
            s.Append(",\"room\":\"").Append(Esc(rooms != null ? rooms.Code : "")).Append('"');
            s.Append(",\"caught\":").Append(catcher != null ? catcher.TimesCaught : 0);
            s.Append(",\"safe\":").Append(p != null && SafeZone.Contains(p.Head.position) ? "true" : "false");
            s.Append(",\"monsters\":[");
            bool first = true;
            var main = MainMonster();
            if (main != null) { AppendMonster(s, main, "THE MONSTER", p); first = false; }
            for (int i = 0; i < clones.Count; i++)
            {
                var h = clones[i] != null ? clones[i].GetComponent<ShapeshifterHunter>() : null;
                if (h == null) continue;
                if (!first) s.Append(',');
                AppendMonster(s, h, "EXTRA " + (i + 1), p);
                first = false;
            }
            s.Append(']');
            s.Append(",\"god\":").Append(ModFlags.GodMode ? "true" : "false");
            s.Append(",\"freeze\":").Append(ModFlags.FreezeMonsters ? "true" : "false");
            s.Append(",\"night\":").Append(night ? "true" : "false");
            s.Append(",\"nofog\":").Append(noFog ? "true" : "false");
            s.Append(",\"flash\":").Append(superLight ? "true" : "false");
            s.Append(",\"jump\":").Append(F1(ModFlags.Jump));
            s.Append(",\"gravity\":").Append(F1(ModFlags.Gravity));
            s.Append(",\"speed\":").Append(F1(ModFlags.Speed));
            s.Append(",\"mspeed\":").Append(F1(ModFlags.MonsterSpeed));
            s.Append(",\"dupes\":").Append(dupes.Count);
            s.Append(",\"msg\":\"").Append(Esc(lastMessage)).Append("\"}");
            return s.ToString();
        }

        static void AppendMonster(StringBuilder s, ShapeshifterHunter h, string name, ArmLocomotion p)
        {
            float d = p != null ? Vector3.Distance(p.Head.position, h.transform.position) : -1f;
            s.Append("{\"name\":\"").Append(name).Append("\",\"state\":\"").Append(h.CurrentState.ToString().ToUpperInvariant())
             .Append("\",\"dist\":").Append(d.ToString("0.0", CultureInfo.InvariantCulture)).Append('}');
        }

        static string Esc(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var s = new StringBuilder(text.Length + 8);
            foreach (char ch in text)
            {
                if (ch == '"' || ch == '\\') s.Append('\\').Append(ch);
                else if (ch < ' ') s.Append(' ');
                else s.Append(ch);
            }
            return s.ToString();
        }

        // The web page the panel serves (kept in one string so the game needs no extra files).
        const string PageHtml = @"<!DOCTYPE html>
<html lang='en'><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>
<title>BREAKTHROUGH MOD MENU</title>
<style>
*{box-sizing:border-box;margin:0;padding:0;-webkit-tap-highlight-color:transparent}
body{background:#0b0606;color:#e9dcd2;font-family:system-ui,-apple-system,Segoe UI,sans-serif;min-height:100vh;
 background-image:radial-gradient(ellipse at 50% -10%,#3a0d0d 0,#0b0606 60%)}
.wrap{max-width:760px;margin:0 auto;padding:18px 14px 60px}
h1{font-size:34px;font-weight:900;letter-spacing:4px;color:#ff3b30;text-shadow:0 0 18px #ff000088,2px 2px 0 #300;line-height:1}
.sub{color:#b89;font-size:13px;letter-spacing:3px;margin:4px 0 14px}
.bar{display:flex;flex-wrap:wrap;gap:8px;background:#1a0c0c;border:1px solid #4a1c1c;border-radius:14px;padding:10px 12px;margin-bottom:14px;font-size:14px}
.bar b{color:#ffb070}
.pill{background:#2a1212;border-radius:999px;padding:3px 10px}
.card{background:linear-gradient(#1b0d0d,#140909);border:1px solid #4a1c1c;border-radius:16px;padding:14px;margin-bottom:14px;box-shadow:0 6px 20px #0008}
.card h2{font-size:15px;letter-spacing:3px;color:#ff7a5a;margin-bottom:10px}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(160px,1fr));gap:10px}
button{font:800 15px system-ui;color:#fff;background:#3a1616;border:2px solid #6a2a2a;border-radius:12px;padding:14px 10px;cursor:pointer;letter-spacing:1px;transition:transform .08s}
button:active{transform:scale(.96)}
button.on{background:#7a1010;border-color:#ff4a3a;box-shadow:0 0 14px #ff2a1a88}
button.big{background:#5a1212;border-color:#c83a2a}
button.calm{background:#183020;border-color:#2e6a40}
.row{display:flex;align-items:center;gap:10px;margin:10px 0}
.row label{flex:0 0 150px;font-weight:700;font-size:14px}
.row input{flex:1;accent-color:#ff3b30;height:28px}
.row span{flex:0 0 48px;text-align:right;color:#ffb070;font-weight:800}
.mon{display:flex;justify-content:space-between;background:#220e0e;border-radius:10px;padding:8px 10px;margin:6px 0;font-size:14px}
.mon .st{font-weight:800;color:#ff5a4a}
.note{font-size:12px;color:#a88;margin-top:8px;line-height:1.4}
#msg{position:fixed;left:50%;bottom:16px;transform:translateX(-50%);background:#2a0e0e;border:1px solid #ff4a3a;color:#fff;padding:10px 16px;border-radius:12px;font-weight:800;max-width:92vw;opacity:0;transition:opacity .3s;pointer-events:none;text-align:center}
#pinbox{position:fixed;inset:0;background:#0b0606ee;display:flex;align-items:center;justify-content:center;z-index:9}
#pinbox .in{background:#1a0c0c;border:2px solid #6a2a2a;border-radius:18px;padding:24px;text-align:center;width:min(360px,92vw)}
#pinbox input{font:900 34px system-ui;letter-spacing:10px;text-align:center;width:100%;background:#0b0606;color:#ffb070;border:2px solid #6a2a2a;border-radius:12px;padding:10px;margin:14px 0}
#err{color:#ff5a4a;font-weight:700;min-height:20px;font-size:14px}
</style></head><body>
<div id='pinbox'><div class='in'><h1 style='font-size:26px'>BREAKTHROUGH</h1><div class='sub'>MOD MENU</div>
<div>Type the <b>MOD PIN</b> from the terminal on the lobby wall</div>
<input id='pin' inputmode='numeric' maxlength='4' placeholder='••••'><button class='big' style='width:100%' onclick='login()'>CONNECT</button><div id='err'></div></div></div>
<div class='wrap'>
<h1>BREAKTHROUGH</h1><div class='sub'>MOD MENU • CONNECTED TO YOUR GAME</div>
<div class='bar'><span class='pill'>MODE <b id='mode'>-</b></span><span class='pill'>ROOM <b id='room'>-</b></span><span class='pill'>CAUGHT <b id='caught'>0</b>x</span><span class='pill'>YOU ARE <b id='where'>-</b></span></div>

<div class='card'><h2>👹 MONSTERS</h2><div id='mons'></div>
<div class='grid'><button class='big' onclick=""cmd('spawn')"">➕ SPAWN MONSTER</button><button onclick=""cmd('despawn')"">✖ REMOVE EXTRAS</button><button onclick=""cmd('hunt')"">😱 HUNT ME NOW</button><button onclick=""cmd('bring')"">🧲 BRING TO ME</button><button id='b_freeze' onclick=""tog('freeze')"">🧊 FREEZE MONSTERS</button></div>
<div class='row'><label>MONSTER SPEED</label><input id='s_mspeed' type='range' min='0.2' max='3' step='0.1' value='1' oninput=""slide('mspeed',this)""><span id='v_mspeed'>1.0x</span></div>
<div class='note'>Spawning extra monsters works when you play solo. In an online room only the host can control the monster.</div></div>

<div class='card'><h2>🦍 YOU</h2><div class='grid'><button id='b_god' onclick=""tog('god')"">🛡 GOD MODE</button><button class='calm' onclick=""cmd('safe')"">🏠 TO SAFE ROOM</button><button onclick=""cmd('tomonster')"">👁 TO THE MONSTER</button></div>
<div class='row'><label>SUPER JUMP</label><input id='s_jump' type='range' min='0.5' max='4' step='0.1' value='1' oninput=""slide('jump',this)""><span id='v_jump'>1.0x</span></div>
<div class='row'><label>GRAVITY</label><input id='s_gravity' type='range' min='0.1' max='2' step='0.05' value='1' oninput=""slide('gravity',this)""><span id='v_gravity'>1.0x</span></div>
<div class='row'><label>WALK SPEED (keyboard)</label><input id='s_speed' type='range' min='0.5' max='4' step='0.1' value='1' oninput=""slide('speed',this)""><span id='v_speed'>1.0x</span></div></div>

<div class='card'><h2>🔦 WORLD</h2><div class='grid'><button id='b_night' onclick=""tog('night')"">👓 NIGHT VISION</button><button id='b_flash' onclick=""tog('flash')"">🔦 SUPER FLASHLIGHT</button><button id='b_nofog' onclick=""tog('nofog')"">🌫 NO FOG</button></div></div>

<div class='card'><h2>📦 DUPE</h2><div class='grid'><button class='big' onclick=""cmd('dupe')"">📦 DUPE WHAT I POINT AT</button><button onclick=""cmd('cleardupes')"">🗑 CLEAR DUPES (<span id='dupes'>0</span>)</button></div>
<div class='note'>Point your flashlight (or look, on keyboard) at a crate, barrel or other prop, then press DUPE. Copies only show in your game.</div></div>

<div class='card'><div class='grid'><button class='calm' onclick=""cmd('reset')"">↺ TURN ALL MODS OFF</button></div></div>
</div><div id='msg'></div>
<script>
let PIN=(location.hash||'').replace('#','')||localStorage.getItem('btpin')||'',S={},busy=false,lastMsg='';
const $=id=>document.getElementById(id);
function toast(t){const m=$('msg');m.textContent=t;m.style.opacity=1;clearTimeout(toast.t);toast.t=setTimeout(()=>m.style.opacity=0,2600);}
async function api(q){const r=await fetch('/api?pin='+encodeURIComponent(PIN)+(q||''),{cache:'no-store'});if(r.status===403)throw 'pin';return r.json();}
function show(s){S=s;$('mode').textContent=s.mode;$('room').textContent=s.room||'NONE';$('caught').textContent=s.caught;$('where').textContent=s.safe?'SAFE':'IN DANGER';$('dupes').textContent=s.dupes;
 $('mons').innerHTML=(s.monsters||[]).map(m=>""<div class='mon'><span>👹 ""+m.name+""</span><span class='st'>""+m.state+""</span><span>""+(m.dist>=0?m.dist+' m away':'')+'</span></div>').join('')||""<div class='mon'>no monster found</div>"";
 for(const k of ['god','freeze','night','flash','nofog'])$('b_'+k).classList.toggle('on',!!s[k]);
 for(const k of ['jump','gravity','speed','mspeed']){const el=$('s_'+k);if(document.activeElement!==el&&s[k]!=null){el.value=s[k];$('v_'+k).textContent=(+s[k]).toFixed(1)+'x';}}
 if(s.msg&&s.msg!==lastMsg){lastMsg=s.msg;}}
async function poll(){if(busy||!PIN)return;busy=true;try{show(await api(''));$('pinbox').style.display='none';}catch(e){if(e==='pin'){$('pinbox').style.display='flex';$('err').textContent='Wrong PIN, try again';}else toast('Lost the game. Is Breakthrough running on this Wi-Fi?');}busy=false;}
async function cmd(c,v){try{const s=await api('&cmd='+c+'&v='+encodeURIComponent(v==null?'':v));show(s);setTimeout(async()=>{try{const s2=await api('');show(s2);toast(s2.msg||'OK');}catch(e){}},250);}catch(e){if(e==='pin')$('pinbox').style.display='flex';else toast('Could not reach the game');}}
function tog(k){cmd(k,S[k]?'0':'1');}
let st={};function slide(k,el){$('v_'+k).textContent=(+el.value).toFixed(1)+'x';clearTimeout(st[k]);st[k]=setTimeout(()=>cmd(k,el.value),150);}
async function login(){PIN=$('pin').value.trim();try{show(await api(''));localStorage.setItem('btpin',PIN);$('pinbox').style.display='none';toast('Connected! Have fun 😈');}catch(e){$('err').textContent=e==='pin'?'Wrong PIN, try again':'Cannot reach the game';}}
$('pin').addEventListener('keydown',e=>{if(e.key==='Enter')login();});if(PIN)$('pin').value=PIN;
setInterval(poll,800);poll();
</script></body></html>
";
    }
}
