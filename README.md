# BREAKTHROUGH

**A VR horror game where you crawl through a dark basement on your hands while a shapeshifter hunts you.**

> **MATURE 17+:** blood and gore, intense violence. This is the game's own age advisory, not an official rating.

## ▶ Play it

**Download:** https://github.com/coolduidd/Breakthrough/releases/latest

- **PC (Windows 10/11, 64-bit):**
  1. Download `Breakthrough-Windows.zip`, unzip it, and run `Breakthrough.exe`.
  2. With a PC VR headset (SteamVR, or a Quest through Link or Air Link) it starts in VR. Without a headset you play
     with keyboard and mouse.
- **Meta Quest (standalone):**
  1. Turn on developer mode for your Quest.
  2. Download `Breakthrough-Quest.apk` and install it with SideQuest (or `adb install Breakthrough-Quest.apk`).
  3. Open it from **Library → Unknown Sources**.

The repository is private, so the download only works for you and for people you invite to it.

---

## The game

You wake up in a bright, tiled safe room at the top of a staircase. Down the stairs is a pitch-dark basement, and
something is waiting down there.

- **Move with your arms.** You have no legs. Push off the floor and walls with your hands to crawl, run, jump and climb.
  Your flashlight is strapped to your right hand.
- **The Shapeshifter.** A pale, legless thing that walks on its long arms. It hides as a **barrel or a crate**. It gives
  itself away when you get too close or touch it. It also hears you slap things nearby, and sometimes it simply gets
  tired of waiting. Then it chases you, shrieking.
  - If it **catches you**, everything goes red and black, and you wake up back in the safe room.
  - If it **loses you**, it searches, slinks off, and becomes a prop again somewhere new.
- **The safe room.** Nothing can get you in the lobby behind the green **SAFE ROOM** sign. The monster won't follow
  you in, won't hear you and won't catch you there.

## Play together online

Use the **room terminal** on the lobby wall. Touch its keys with your hand in VR, or look at a key and click without a
headset.

| Button | What it does |
| --- | --- |
| **PUBLIC** | Joins any open public room, or starts a new one |
| **PRIVATE** | Makes a private room; its **code** shows on the screen, ready to share |
| **JOIN** | Type a friend's room code on the keypad, then press JOIN |
| **LEAVE** | Leave the room (if you're the host, the room ends) |
| **MONSTER** | Become the monster yourself |

- Up to **8 players** per room.
- Every player is a furry, legless creature with their own fur colour.
- Everyone sees the same monster and hears each other's footsteps (well, handsteps).

### Be the monster

Press **MONSTER** in a room and you *become* the Shapeshifter:

- You see through its eyes, in the dark, with red monster vision.
- You can turn into a prop and lie in wait.
- When you grab a player you **rip off their arm, their head or their body**. Blood bursts out, the stumps spurt, and
  blood splatters the floor and walls. They black out and wake up in the safe room.
- You can never enter the safe room.

## Mod menu

Breakthrough has a built-in mod menu you control from a phone or computer while you play.

1. Start the game (Quest or PC). Make sure your phone or PC is on the **same Wi-Fi**.
2. Look at the room terminal in the lobby. While you play solo, its middle line takes turns showing
   **MODS ON YOUR WIFI:**, an address like **192.168.1.23:8977**, and **MOD PIN 1234**.
   (On PC the address and PIN are also in the bottom-left corner of the window.)
3. On your phone or PC, open `http://` plus that address in the browser (for example `http://192.168.1.23:8977`),
   type the PIN and press CONNECT.

| Section | Mods |
| --- | --- |
| Monsters | Spawn extra monsters (solo only, up to 6), remove them, HUNT ME NOW, BRING TO ME, freeze, monster speed |
| You | God mode, teleport to the safe room or to the monster, super jump, gravity, walk speed (keyboard) |
| World | Night vision, super flashlight, no fog |
| Dupe | Copies the prop you point your flashlight at (crates, barrels and so on); dupes only show in your game |

- The PIN changes every time the game starts, so only people who can see your terminal can use your mods.
- In an online room, only the host can control the monster. God mode protects you when you play solo or host.
- Some Wi-Fi networks (school, hotel or guest networks) block devices from talking to each other; then the panel can't connect.
- The code is in `Assets/Scripts/ModPanel.cs`. It starts by itself, so no scene changes are needed.

## Controls

| | VR headset | Keyboard and mouse |
| --- | --- | --- |
| Move | Push off surfaces with your hands | W A S D (Shift to sprint, Space to jump) |
| Look / turn | Your head; right stick snap-turns | Mouse |
| Flashlight | A button (right controller) | F |
| Press terminal keys | Touch them with your hand | Look at a key, then click or press E |

**As the monster:**

| | VR headset | Keyboard and mouse |
| --- | --- | --- |
| Walk / run | Left stick (click it to run) | W A S D, Shift to run |
| Turn | Right stick | Mouse |
| Grab and rip | Grip or trigger, with a claw on a player | Click while looking at a player |
| Shapeshift into a prop and back | A or X | Q |
| Stop being the monster | Hold B or Y for a second | M |

## Opening the project

1. Install **Unity 6000.6.1f1** (Unity 6.6), with Android Build Support if you want to build for Meta Quest.
2. Open this folder in Unity Hub. Unity rebuilds the `Library` folder the first time, which takes a few minutes.
3. Open `Assets/Scenes/Basement.unity` and press **Play**. It works with a PC VR headset through OpenXR (SteamVR or
   Meta Quest Link), and without one, on keyboard and mouse.

- **Online rooms** use Unity Gaming Services (Multiplayer Services: Lobby and Relay) through the project's linked Unity
  Cloud project.
- **To test with two players on one PC**, activate the `Two Players` Multiplayer Play Mode scenario
  (`Assets/Settings/PlayMode/Two Players.asset`) before pressing Play.

How the networking works, and how it was tested, is in [NETWORKING.md](NETWORKING.md).

## Built with

- Unity 6.6, Universal Render Pipeline, OpenXR, Input System
- Netcode for GameObjects 2.14, Unity Multiplayer Services 2.6 (Lobby and Relay), Multiplayer Play Mode
- AI Navigation for the monster's pathfinding

The models, textures, sounds and code are all original and were made for this project. The creature, the
shapeshifter, the basement and the lobby were sculpted and generated procedurally.
