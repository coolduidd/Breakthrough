# Breakthrough — networking decision record

Online rooms for up to 8 players who explore the basement together while one AI shapeshifter hunts them.

## 1. Installed versions (quoted from the project)

- `ProjectSettings/ProjectVersion.txt`: `m_EditorVersion: 6000.6.1f1`
- `Packages/manifest.json`:
  - `"com.unity.netcode.gameobjects": "2.14.0",`
  - `"com.unity.services.multiplayer": "2.6.0",`
  - `"com.unity.multiplayer.playmode": "3.0.0",`
- `Packages/packages-lock.json`:
  - `"com.unity.netcode.gameobjects": { "version": "2.14.0", "depth": 0, "source": "registry"`
  - `"com.unity.transport": { "version": "6.6.0", "depth": 1, "source": "builtin"`
  - `"com.unity.services.multiplayer": { "version": "2.6.0", "depth": 0, "source": "registry"`

## 2. (Unity Netcode only — not applicable to NGO)

## 3. Stack, topology and authority

- **Stack:** Netcode for GameObjects (NGO) 2.14. The game is a small co-op room (≤ 8 players), entirely GameObject-based, with no
  competitive or ranked play and no need for client prediction, so NGO is the fit. The deciding requirement is that the existing
  GameObject game (VR arm locomotion, NavMesh monster) keeps working unchanged offline and gains rooms on top.
- **Rooms:** Unity Multiplayer Services sessions (`MultiplayerService.Instance`, installed source
  `Runtime/Multiplayer/MultiplayerService.cs`): quick join `MatchmakeSessionAsync(QuickJoinOptions, SessionOptions)` with
  `CreateSession = true`, private rooms `CreateSessionAsync` (`IsPrivate = true`), and `JoinSessionByCodeAsync(code)`. Every room
  uses `WithRelayNetwork()`, so the session's default network handler (`GameObjectsNetcodeNetworkHandler.cs`) starts NGO as host or
  client itself (`NetworkManager.StartHost()` / `StartClient()` in `NetworkManagerSession.cs`). Game code never calls them.
- **Topology:** client-hosted listen server over Relay. The host's machine runs the authoritative monster. If the host leaves,
  the room ends and everyone drops back to solo play (no host migration).
- **Authority:**
  - Each player's head and hands: **owner** authority (`NetworkTransform.AuthorityMode = Owner`). This is a trusted, cooperative
    room with no scoring, so owner-driven poses are acceptable and give zero-latency local movement.
  - The monster (position, facing, form, hunting state, target, catches): **server** authority. Its brain
    (`ShapeshifterHunter`) runs only offline or on the host; clients only present it.
  - Fur colour slot: **server** assigns it on spawn (lowest free of 8).
- **Audience:** on 2026-12-22 the owner chose adults 17+ (gore in monster mode). Sign-in stays anonymous, with no
  names, text chat or voice chat; room codes come from the service. The Unity Cloud project is still marked
  child-directed (COPPA) and the owner must switch that off in the dashboard.

## 4. (Unity Netcode only — NGO has no prediction)

## 5. Probe of the chosen authoring path (NGO)

Run in a Multiplayer Play Mode scenario (`Assets/Settings/PlayMode/Two Players.asset`: Main Editor + clone "Player 2",
pid 2272, project `Library/VP/mppm1c1bd040`), on 2026-12-22 04:58–04:59 UTC, after `Assets/Scripts/NetworkPlayer.cs` was written.
Direct UnityTransport on 127.0.0.1:7777 (real UDP sockets between two processes; Relay is exercised later through the session).

- The installed pipeline has no `netcode.gameobjects` command group (`unity command --query netcode` returns nothing for NGO
  2.14), so there is no `audit` command to run first, and state was read with `script run` instead. Recorded as a tooling gap.
- Host (main Editor) after `NetworkManager.StartHost()`:
  `listening=True server=True host=True client=True connectedClient=True localId=0 transport=UnityTransport`
  `client 0 rtt=0ms` / `client 1 rtt=10ms`
  `obj 1 'NetworkPlayer(Clone)' owner=0` / `obj 2 'NetworkPlayer(Clone)' owner=1`
  `player owner=0 color=0 isOwner=True` / `player owner=1 color=1 isOwner=False`
- Clone after `NetworkManager.StartClient()`:
  `listening=True server=False host=False client=True connectedClient=True localId=1 transport=UnityTransport`
  `rtt to server=72ms`
  `player owner=0 color=0 isOwner=False` / `player owner=1 color=1 isOwner=True`
- Result: the registered player prefab (`Assets/Prefabs/NetworkPlayer.prefab`, listed in `Assets/DefaultNetworkPrefabs.asset`)
  spawned for both connections, and the server-written `NetworkVariable<byte> colorIndex` read the same on both processes.

## 6. (Unity Netcode only — not applicable to NGO)

## Replication plan

| Value | Writer | Replicated as | Notes |
| --- | --- | --- | --- |
| Head, left hand, right hand pose | owner | 3 child `NetworkTransform`s (owner authority, no scale) | Copied from the local VR/desktop rig every frame |
| Torso, arms, fur, face | — | derived locally | Torso yaw follows the head; arms use `ArmVisuals` IK |
| Fur colour slot | server | `NetworkVariable<byte>` | Also tints the owner's own hands |
| Hand tap (sound + monster hearing) | owner | `Rpc(SendTo.NotMe)`, unreliable | Server validates range and rate before the monster hears it |
| Caught | server | `Rpc(SendTo.SpecifiedInParams)` to the caught owner | Owner plays the fade and respawns itself |
| Monster position + yaw | server | `NetworkTransform` (server authority, Y rotation only) | NavMeshAgent is off on clients |
| Monster form | server | `NetworkVariable<byte>` (the form it is becoming) | Clients animate the change; late joiners snap |
| Monster hunting state | server | `NetworkVariable<byte>` | Clients derive breath, agitation, shriek, lunge and scream from transitions |
| Monster target | server | `NetworkVariable<ulong>` (client id) | Clients point the head at that player |
| Who plays the monster | server | `NetworkVariable<ulong> controller`, plus `NetworkObject.ChangeOwnership` | The monster's `NetworkTransform` uses owner authority, so its owner (the host, or the player who is the monster) moves it. `DontDestroyWithOwner` is on |
| Player is the monster | server | `NetworkVariable<bool> isMonster` on `NetworkPlayer` | Hides their body and makes them uncatchable |
| Monster player's shapeshift / grab | owner → server | `Rpc(SendTo.Server, Owner)`: `ShiftRpc`, `GrabRpc` | The host checks the form, cooldown, reach (2.2 m), line of sight, and that the victim is catchable |
| Torn-off part | server → all | `Rpc(SendTo.ClientsAndHost)`: `GoreRpc` (victim, part, pull) | Every machine plays the gore locally (`Gore`); the victim sees it first-person |
| Safe room | — | derived locally | `SafeZone` box: heads inside can't be targeted, heard or caught; no NavMesh past the doorway |

## Lifecycle

- **Scenes:** one scene (`Basement`, build index 0). Scene management stays on, and the server sets client synchronization
  to `LoadSceneMode.Additive`, so a joining client keeps its loaded basement and its own rig instead of reloading.
- **Join:** the player object spawns with a server-assigned colour; the owner starts sending poses at once.
- **Leave / host loss:** the client shuts down NGO and returns to solo play. The local monster brain takes over again
  and goes back into hiding. A dropped client's avatar despawns with its connection.
- **Offline:** no session, NGO not listening; everything runs exactly as before.
- **Editor note:** Enter Play Mode Options skip domain reload, which can leave a disposed `NetworkSceneManager` on
  the NetworkManager. `RoomManager.Awake` clears it while nothing is running (editor only).

## 7. Cross-process verification (Multiplayer Play Mode, Relay, after the last networking code change)

Run 1 (2026-12-22 ~05:20–05:40 UTC), private room `RWFJP8`:
- Host: `phase=InRoom code='RWFJP8' private=True host=True ... protocol=RelayUnityTransport`, `client 1 rtt=115ms`.
- The clone typed the code on its terminal keypad and pressed JOIN:
  `phase=InRoom code='RWFJP8' private=True host=False players=2/8 ... localId=1 protocol=RelayUnityTransport`, `rtt to server=124ms`.
- Monster parity once it settled:
  - host `pos=(-1.32, 0.02, 2.47) yaw=351 form=2->2 state=Lurking authority=True`
  - clone `pos=(-1.32, 0.03, 2.46) yaw=351 form=2->2 state=Lurking authority=False agentOn=False`
- Client-driven event: the clone's slap 3.4 m from the disguised monster reached the host, which went `Revealing target=1`,
  then `Hunting target=1`. The clone's `timesCaught` went 11 → 12.
- Leave and rejoin:
  - The host dropped to 1/8.
  - The clone rejoined as client 2 with one avatar (`obj 4 'NetworkPlayer(Clone)' owner=2`, colour slot 1 again).
  - When the host left, the clone showed `PLAYING SOLO | LOST THE ROOM` within 1 s, and both monsters went back to solo.

Run 2 (~06:00–06:10 UTC, after the monster-mode code), room `9FW9WC`:
- The clone pressed MONSTER:
  - host `controller=1 owner=1 brainPaused=True hunterAuthority=False agentOn=False | player 1: monster=True visible=False`
  - clone `localIsController=True controlActive=True agentOn=True ... vision=1.0`
  - The host's terminal showed `2/8 MONSTER:BLUE`; a second MONSTER press gave `MONSTER IS TAKEN`.
- Grab: the monster read `(1.00, 0.03, 2.35)` on the host and `(1.00, 0.02, 2.35)` on the clone.
  - The host (victim) lost an arm first-person: `torn parts=1 blood splats=6 caught=True x1`, and it respawned in the safe room.
  - The clone saw the avatar torn: `torn parts=1 stumps=2`.
  - The gore reached the monster player's screen 143 ms after the grab was sent.
- Quit: `controller=AI owner=0 ... hunterAuthority=True agentOn=True state=Relocating`, and the clone was back in the safe room.
- Game code logged no warnings or errors on either instance. The clone's editor did log its own MPPM and Package Manager messages.

Solo regression after all changes passed:
- hunt: reveal 0.81 s, catch 0.68 s, the player wakes in the safe room
- VR arm locomotion: 1.42 m/s walk, 4.9 m/s jump, climb to 3.19 m
- desktop: walk, jump, stairs
- safe room: the monster gave up the chase 0.1 s after the player entered, and caught no one

## Gaps

- No network emulation. NGO 2.14 has no `netcode.gameobjects` CLI group (so no `audit` either), the UnityTransport debug
  simulator is obsolete, and Multiplayer Tools isn't installed. Only real Relay latency (~115–124 ms) was exercised.
- No player builds or headsets were used. The monster mode's VR controls weren't tried on hardware.
- Deferred by design: catches by the AI monster fade to black without gore; gore is only for a player who is the monster.
