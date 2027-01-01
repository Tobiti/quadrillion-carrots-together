# Quadrillion Carrots multiplayer mod: investigation notes

## What the game is built with
- Unity **6000.6.7f1**, **IL2CPP** backend (`GameAssembly.dll` + `global-metadata.dat` **v108**), D3D12, URP.
- Gameplay code in `Assembly-CSharp.dll` (plus `TryMyGames.*` studio libs). Notable libs: ECM2 (character controller), DOTween, UniTask, Addressables, Newtonsoft.Json, Unity Input System, Steamworks.NET 2025.163 (`steam_api64.dll`).
- Identifiers in metadata point at the core loop: a player `_character` with `_characterMovement`, `_fields` / `_currentField`, `_carrots`, `_carrotsPerPull`, `_collectedCarrots`, upgrades, explosive carrots, mandragoras, saves (`_cachedSaveId`, `_lastSaveTime`). There's even a `_multiplayerSupport` field somewhere (to check).

## Mod loader status (Dec 2026)
- Stock BepInEx 6 (be.793) fails on metadata v108: bundled Cpp2IL is too old, and the newer Cpp2IL needs Il2CppInterop ported to AsmResolver 6 ([BepInEx#1428](https://github.com/BepInEx/BepInEx/issues/1428), [Il2CppInterop#295](https://github.com/BepInEx/Il2CppInterop/issues/295)).
- MelonLoader: no confirmed Unity 6000.6 support.
- Cpp2IL `development` (e57e5d5) does support v108; built locally in `tools/cpp2il-bin` (with a local .NET 10 SDK in `tools/dotnet`).

## Proposed approach
1. **Loader**: our own small native loader, no BepInEx. A proxy DLL (e.g. `winhttp.dll`) dropped next to the exe, removable at any time, no original files modified. It waits for `GameAssembly.dll`, then uses the exported IL2CPP C API (`il2cpp_class_from_name`, `il2cpp_class_get_method_from_name`, `il2cpp_runtime_invoke`, field get/set) to read and write game objects, and MinHook to hook methods (method pointers come from `MethodInfo`).
2. **Sync model**: client-authoritative for each player's own character (position/rotation/animation at ~20 Hz, interpolated remote avatar), host-authoritative for world state (field progress, carrot pulls, unlocks); clients send intent events, host applies and broadcasts.
3. **Transport**: an abstraction with UDP loopback/LAN first (needed for testing two instances on one PC under one Steam account), then Steam Networking Messages for real play over the internet.
4. **Test harness**: launch two windowed instances (`-screen-fullscreen 0 -screen-width 960 -screen-height 540 -logFile <path>`, `steam_appid.txt` if needed), the mod exposes a local JSON control port per instance (dump state, move character, trigger actions), and a Python script asserts host and client agree.

## Class and method map
Cpp2IL run against `GameAssembly.dll` gives the class/method map used to choose what to hook. Its output (`dump/`)
is game-derived and stays out of the repository.

## Steam networking branch (steam-net), paused 2026-12-06
- Next: first `test steam --deploy` run timed out waiting for the control port (game didn't reach the mod's init or crashed): read runs/steam/*.log, fix, then rerun `test steam` and the UDP regression `test all`.
- Then merge to master and write README play steps; a real join needs a second Steam account (a friend).

## Movers (robots, mandragoras, boxes, flying carrots), merged 2026-12-07
- Unreliable `MsgType.Stream=20` (host relays) carries poses: sub-types 1 boxes, 2 robots, 3 creatures. Movers events use ids 60-79.
- How they are written is in Poses.cs (linkcheck reads them back): a rotation in 6 bytes. What a robot plays and carries goes
  along for half a second after it changed and then once a second, and so does a creature's id (random and longer than the rest):
  a client waits up to a second for the id of one it doesn't know. While someone is still loading, everything is in each packet.
- What goes to one player, or from a player to the host, in one frame goes out as one packet (`MsgType.Bundle=21`, Bundle.cs):
  with many friends nearly all that a host sends is what it passes on from the others. `Net.Frame()` in Mod.Tick is that frame. A
  new message needs nothing for it. Only a player's first Hello and the answers to strangers go alone.
- Boxes get net ids `(creator << 24) | counter`; the carrier owns and streams the pose, others hold it kinematic. A sale sets `Coins.Value` directly, so `WorldService.CompleteSale` sends the coin delta.
- Robots are keyed by Fnv32(SaveId); clients skip `Robot.Update/LateUpdate`, disable the NavMeshAgent and replay two animator layers.
- Mandragoras: `WorldService._mandragoras` stays empty in this build; the live ones are the `Actor` of `_mandragoraSpawns` entries (key = save id, `runtime/<guid>`, random per machine). A connected client skips `WorldService.SpawnMandragoras` and creates the host's creatures with `SpawnMandragora(pos, GetClosestSpawnArea(pos), id)` from the stream. The game only activates creatures within 90 m of its own player, so the host makes `Character.get_position` answer with another player's place while a creature near them thinks (PlayerPlace.cs, Creatures.cs).
- Expansion (Expansion.cs): rafts, bridges, targets and wild exploding carrots are one-way changes, sent once by save id.
  A wild carrot that wakes is told too (whom it runs at, from where); each game runs the chase, that player's game says when it goes off.
- `WorldService.PlayExplosionVfx` has two overloads with the same effect (every caller read, build 27552034): with a normal for grenades and a
  raft that bursts when it lands (without sound), without one for exploding carrots, wild or the boss's. What goes off in one game is sent
  (`Ev.Explosion`); rafts and the boss's carrots go off in every game and aren't. `explosions_played` in the tests counts all of them.
- Boss (Boss.cs): the host runs it (same position trick, another target every 8 s); clients follow phase, pose, animation
  and health, and send their hits. Health stays in the game's own units: hits are divided by 1.5^(players-1) (players: the host's boss_players at most), so the save
  and the health bar need no change. Carrots knocked out have no save id (next point). A client's boss has the phase of a fight but not the coroutine the game runs it with. Who leaves
  gets both sorted by the game itself: out of a jump to the ground (`BossShockwaveAttack.dth`), then on its way home (`drg`),
  from where `Update` starts a new fight if the player is near. Left in Fighting without one it stands still for good.
- Shared boss carrots (Loot.cs, events 87-89 and 93): every spill (`SpawnPhysicalCarrots`) runs in the host's game, and the
  host writes an id of -1000 and below into `PersistentId`. The game only tests that field's sign (all of
  CarrotManagerBurst read, build 27552034), keeps it from the air to the chunk and back, and saves loose carrots without it.
  So a joiner empties `DroppedCarrots` and `PendingDrops` of the world it got and asks for the list. Each game compares five times a
  second which of the ids it still has; gone = picked up here, the host grants or refuses it, a refused one leaves the inventory
  again.
- Lever for lost carrots (Lever.cs): `WorldService.ReplantLostCarrots` plants what lies around, then the cargo of boxes and
  robots, then what is missing (`Pulled` - sold - pending sales - `GetCarrotCargoByField` - lying), then dead mandragoras. The
  others' carrots are added to that cargo. A carrot that is planted again can't be told by the carrot check, so the host drops
  everyone (`HostWorldChanged`) and they load the world again; the revision of what they had is raised, so that copy counts.
- Sales take half a second (`WorldService.BeginSale` to `CompleteSale`). A save has those under way in `PendingSales`, and
  `RecoverPendingSales` ends them while a world loads: paid, and added to the field's sold carrots. A joiner empties that list, as
  it gets the end of the host's sales as events (Join.cs).
- Drones: the game ships no `DroneSwarm` (not in the scene, not in loaded assets; only a `Robot_Drone` CollectorDrone prefab), so there is nothing to sync.

## Other versions
- A game says its protocol number first: in `Hello`, and on Steam in the lobby's `proto`. With another one the host answers
  `Reject`: its own number and its version in words. All versions so far show that text ("... has multiplayer mod version X ..."),
  so X also says where the version is from: an original 1.0.2 tells its player to run "the newest QCMP-Setup.exe", and that one
  brings the original again. 1.0.2 to 1.0.2.2 take anything behind the version for a list of mods.
- This fork's numbers start at 101, the original had 17 in 1.0.2. Who is in the same version but may not come in (password, other
  mods, removed, full) gets `TurnedAway` with the reason.
- Files: only OldFiles.cs knows the forms of older versions. It rewrites a file the first time it is read and keeps the old one
  beside it (`qcmp-players-<run>.json.<time>.old`). That one is the only file that changed since 1.0.2.

## Production audit (2026-12-07)
- Reconnects: Welcome carries a random host session id. A client that lost the host (timeout, host `Reset` for
  unknown senders, or the host's Bye) keeps playing, says Hello every second, and when welcomed again goes back to the main
  menu (`StateService.LoadMenu`) and reloads the host's world, because events from the gap are lost both ways.
  A player who goes to the main menu leaves the session (Session.Tick). With role = client in qcmp.ini the world is
  requested again instead (its copy on disk is stale).
- Steam: lobby data `host_id`; clients leave when the host says goodbye or leaves the lobby, and refuse a lobby whose
  owner isn't its host. `Application.Quit` is hooked to say goodbye.
- Steam takes every program that a game starts for a part of it (`logs/gameprocess_log.txt` in Steam's folder: "adding PID ... as a tracked
  process"), and doesn't start a game it has as running. So "Update now" has Explorer start the setup: that is no child of the game.
- Wallet: the host sends each client its total every 2 s with the last reliable seq it had sent; a client with nothing in
  flight takes it (fixes float drift at huge amounts).
- `Sync.Inventory()` reads `WorldService.Inventory`: FindAnyObjectByType sometimes returned nothing right after a load.
- Clients redirect only `World*` save files (own settings/achievements/NG+ stay); `save_dir` redirects everything
  (`save_all = 0` for the world-only mode in tests), also with role = off.
- The mod itself brings an old qcmp.ini up to date (`OldFiles.Settings`), also for who unzips it by hand. Pre-Steam files (role = off,
  name = Player) are written anew and kept as qcmp.ini.TIME.old; any other only gets what is new at its end. `qc.py package` makes the zip.

## Scrambled names (game update of 2026-12-15, Steam build 27417433, Unity 6000.6.11f1)
- `global-metadata.dat` is encrypted (Cpp2IL can't read it) and most method names and some class names are scrambled
  (`WorldService` = `bk`, `SaveDugUpCarrot` = `oe`). Fields, Unity messages, compiler-generated classes and the order
  of the declarations are unchanged.
- The mod asks for real names; `src/qcmp/names.txt` (embedded, read by Names.cs) translates them for this build, and the mod stays off in any
  other. After an update `harness/names/adapt.py` makes it again from the old build's list and the new one's (docs/DEVELOPING.md).
- The scrambler hands out a, b, ... z, ba, bb... in the order of the declarations, anew for every build. A method and all that override it share one
  name. The numbers in `<Fight>d__227` and `<>c__DisplayClass69_0` are places in the class and shift when it gets more methods.
- Order and signature can't tell methods apart (`Field.AddPulled` and `RemovePulled` stand side by side and both take a number): half of
  those in names.txt have another one in their class that takes and returns the same. Their code can: only 12 of 973 have a real twin there. So
  `classlist --code` writes down for each method how many instructions it has, a checksum of them without the numbers, one with them, and 32
  samples that say how much of changed code is the same. Addresses are left out, and `this` fields and readable methods go in by name:
  what is elsewhere in another build doesn't count. `match.py` says what it makes of that.
- names.txt says what each method takes and returns, and the lookup (Il2Cpp.cs) refuses one that is something else: a wrong name would be that of
  some other method, and a hook on that one reads registers that hold something else. `initcheck` looks up every row, and compares every hook with
  what Windows' calling convention makes of the real method.
- The lookup asks names.txt before it takes the name as it is: `GetName` of a chest is `bca`, and the `GetName` that it also has is Unity's.
- il2cpp's image only lists generic classes as such (`ToolUpgrade<T>`). Those that code was made for (`ToolUpgrade<float>`) are only found as
  the parents of others.
- Coins, carrots and keys are ObscuredFloat/ObscuredInt (Anti-Cheat Toolkit): only read and set them through the
  stat's Value/SetExact. The game's code uses none of the toolkit's detectors.
- Saves: since this update `FileRecovery` (TryMyGames.Platform) writes the save and a history
  (`Quadrillion Carrots.recovery`, next to the save folder) to paths it fixed at startup, without GetSystemPath. That
  got around the redirect, and a test wrote over a real save on 2026-12-15 (put back from that same history). Now there
  are three layers: the redirect (Saves.cs), a guard in version.dll that makes writes to the real folders fail, and
  `harness/realsaves.py`, which copies the real saves before a test, watches them, and stops and restores on any change.
  After a game update run `harness/names/savecheck` BEFORE the first launch: it runs the game's own storage code with
  the real hooks in a scratch folder.
- `FileRecovery` writes a save beside `World.bin` and swaps the two (`File.Replace`), so that file is whole at any time; the one before goes
  into the history, which has three. At the start it takes `World.bin` if it can read it, and the newest of the history only if not. It refuses
  to write over a file that changed since it last saw it: put a save back only while the game is closed (savecheck does all of that).
- `World.bin` has the run's Guid in it as 16 raw bytes, once, and `TotalPlaySeconds` as a raw double. That is how WorldCopies.cs knows
  on another thread, without the game's code, whether a file is that world at that save.
- Steam Cloud takes `World.bin` along, but not `qcmp-players-<run>.json`.

## Carrot desync (2026-12-16)
- `SaveDugUpCarrot` on a carrot that is already dug up only runs `ForgetDugUpCarrot`: it takes it off `_savedDugUpCarrots`,
  the list the next save is made from. Always call it before `Chunk.RemoveAt` on a lying carrot (`TakeLying`).
- `RemoveCarrotAt` / `HarvestCarrot` don't mean "picked up": with a full inventory or a tool that can't pick up, the
  carrot is only launched. The mod follows such carrots (`FollowCarrot`) and tells the others once it's clear.
- `CarrotBitSet._chunks` is now `Dictionary<int, Chunk>` with `Chunk { ulong[] Words; bool Shared }` (was `ulong[]`).
  `ReadBitSet` compares what it reads with the set's count and turns the check off when they differ.
- Where the game's arrays, texts, Lists and Dictionaries and Unity's NativeLists have what is in them is written down in Il2Cpp.cs only. Look up
  a field that holds one with `ListField`, `TableField` or `NativeListField`: they compare its layout and types at the start, and the mod
  doesn't start if they are others. `initcheck` lets the game's own code fill some and reads them.
- A place in a Dictionary that was freed by a removal has the hashCode -1 in this game, and its `next` is the next free place (newer .NET marks
  `next` instead). A number that was its value is still there.
- Each game simulates the rolling and flying itself, so a carrot can get into a sell point in one game only, or in several.
  One game may sell it, whoever dug it up or touched it last (the others have it in `FlungElsewhere`), and it tells the
  others at once (`CarrotSold`, CarrotSales.cs): the check would put it back, to be sold again.
- A friend whose host stopped can host that world from the pause menu, without loading it again: then only `SessionEnds` and
  `SessionStarts` (Forget.cs) come in between. Until 1.0.2.4 `FlungElsewhere` was left over there, and nobody could sell those carrots.
- Two players who take the same carrot before they hear of each other (bag, robot, blast, sell point): `CarrotTaken` says who
  took it and what it was sold for, and the host's record `GoneForAll` says who was first (Taken.cs). The other one's game gives
  one of that field back (`CarrotLate`): out of the bag, or, when it is sold or in a box by then, its coins and one of the field's
  count (`CarrotUnsold`). All carrots of a field are worth the same, so it needn't be that very one.
- A client's bag report must come after what it took (`StoreInventory` tells that first), or the host would store a carrot it
  is about to refuse. `PlayerInv.LateSeen` says which refusals a report already goes without.
- All that gives coins (every caller read, build 27552034): `CompleteSale`, `PlayCoinPickup` (chests, coin piles), and `EarnCoins`, which only the
  giant carrot and the luck of bare hands use; a blast that is replayed has no tool, so no luck. Keys: `AddKey` from field pillars (and loose
  keys, which this build has none of). Mandragoras: catching one. Ultimate points: the three kinds of stones and holes that take a mandragora.
  Each of them that is there once is settled when two players do it at the same moment (column `Twice` in Messages.cs).
- `Field.AddCollect` cuts off at the field's total, and `Field.Update` only counts the shown number up: hence `SoldOver` and
  `CountUnsold`.
- A box that two players grab and sell within the delay is settled in the same way: `GoneBoxes` is the host's record of who had it
  first and what was in it, `BoxDespawn` says if it was sold. Every sale of a box (`SellPoint.TrySellBox`, `SellPoint.Interact`,
  `Robot.SellBox`) empties it with `CarrotBox.RemoveCarrots` before `DespawnCarrotBox`, so its contents are read there.
- `CarrotTaken` goes out at once, the bag up to 250 ms later. If the connection breaks between the two, or the host saves or pulls
  the lever there, the host puts the carrots into the bag it stores (`Unreported`). So a client must report after every pickup,
  also if the bag is the same again. Keys, mandragoras and the like: their report goes out with the event (`ChangesInventory`).
- Not settled: when the host quits while the news of such a clash is still on its way, the save has the coins of both sales.
- The game sells in one more place: a moving carrot below `WorldService.RespawnPlaneHeight` is paid and removed
  (`CullInteractiveCarrots`, every frame, without `TrySellDynamicCarrot`). Elsewhere than in the game that may sell it, it
  lies down there for 10 s (`Fallen`): if nobody told of it by then, the host is paid for it.
- `Chunk.LooseCount` is right for every carrot that lies around, with an id or without (checked on 8000 of them after
  random rounds): `LooseChunks` skips the chunks that have none, nineteen in twenty. The carrot check does so too, and walks
  a thirtieth of the others at each look, in case that count is wrong one day (it is logged then). All of them only at the first
  look in a world and when it puts something right.
- The carrot check (CarrotView.cs, CarrotCheck.cs) looks once a second. One answer of the host is enough to put a carrot right,
  without waiting to see it again: there is one ordered line to each player, and the host passes on what a client tells before it
  does it itself. So what the host knew when it answered is known here, and what was told here before the question is known
  there. That only holds for the answer to this very question, hence the number in both: with a slow line a block is asked for
  again before the first answer is there, and that one doesn't know what was told in between.
- What isn't told yet has to be marked as busy (`Fill`), or the check undoes it: in the air, waiting for the launch, followed,
  dug up in a blast of its own (`DugInReplay`), taken but not told (`_told`), and on the host also what couldn't be knocked out
  there and lies at the digger's (`NotLaunched`). Whoever adds another way to wait has to add it there.
  `harness/linkcheck/CarrotChecks.cs` plays this with up to 17 players on slow lines: that is how
  the last one was found, and that the number is needed.
- Every pickup of a lying carrot, by a robot too, runs `SaveDugUpCarrot` (hooked). Robots also take carrots out of the air:
  then only `Robot.CollectCarrot(field)` runs, so `AirTick` looks which one is gone. A sell point that was just bought does the
  same for a few seconds, only in the buyer's game (`VacuumIntoSellPoint`), even to one that was launched in that very frame.
- The boss heals by eating carrots, without `SaveDugUpCarrot`, but only those of its own field. None are planted there: they
  all came out of it and are shared by id (Loot.cs).
- Between a blast and the launch (`WaitingToLaunch`) a carrot is neither in a chunk nor in `_interactableCarrots`. It isn't
  gone: whoever asks what moves (`LooseMoving`) gets it too.
- Making a hook live stops all threads of the game, 45 ms each time: at the start they all wait for `Hooks.GoLive`,
  and then those of each player mod. The hooks of a mod that failed are removed, not just off: "all" would turn them on.

## A controller for the tests (2027-01-01)
Read in the game's code:
- On PC the game takes any controller through its own bindings. `ControllerManager` (other controllers off, "controller
  disconnected") does something on consoles only.
- The Input System drops events without focus only if the game doesn't run in the background, and it does. But a device that is
  added, or there when the focus goes, is asked through Windows whether it works in the background. One that only the Input System
  knows can't answer and is switched off. `Pad.cs` writes the answer into `InputDevice.m_DeviceFlags` (enabled, runs in the
  background, both asked), so the game's own setting stays as it is.
- An event is read at the start of the next frame, and a button counts only if an update saw it down: `Pad.Tick` lets go before the
  control port reads the next command, never in the same frame as the press.
- Buttons: RT uses the tool, X interacts (held: lifts a robot), A jumps, B crouches and goes back, LB/RB change the tool, left stick
  pressed sprints, Y upgrades, Start the pause menu, Select the map, down on the cross carrot vision and the journal.
- Bare hands count a button only in the frame it goes down: one hit a press, until the first upgrade (`ToolStats.HoldToHarvest`, read in
  `Tool.cig`) makes holding it enough. So a held trigger alone never pulls a carrot in a new world: `Pad.dig` presses and holds.
- Free while the player walks around (action maps Player and HUD): the cross but for down, the right stick's press, the left trigger.
  The emote wheel uses up (`Controller.cs`).
- The maps (Player, UI, HUD, Safe) are switched by `InputMapChanger` (TryMyGames.UIManager): `OnInputChanged` sets each one as the
  screen on top asks for it, whatever it was before, in the first frame after `_isDirty` is set. So the mod can switch maps off
  and get them back right, also if a menu came up meanwhile. A device that is off can't be read, so for a controller it's the maps.
  The chat and the boxes for an address or a password do both: keyboard and mouse off, and the maps if there is a controller.
- After a button of a controller the game locks the mouse pointer in its menus too (`_canShowMouse`): a locked pointer doesn't mean
  that the player walks around. `IsActionMapRequested("Player")` does.
- The release build lacks code it doesn't use, such as `InputControl.ReadValueAsObject`. `EvaluateMagnitude` of a stick's four sides is there.

## From one world into another (2027-01-01)

Read in the game's code and in logs of the tests, unless it says otherwise:
- `StateService.IsTransitioning` is true from New Game, Continue or `LoadMenu` until the player can do something, which includes the intro and sitting
  down on the chair. Meanwhile the game ignores the next such call without a word, and so does the main menu while `MenuScreen._checkingSaves` is set. The control
  port's `state` has both as `busy`: the tests wait for that and no longer for a time that is long enough.
- What is made while the scene `Intro` is the active one belongs to it and is gone with it. A host's mandragora that came up on the client in that
  second stayed away for good, though the host went on sending it. (Concluded from one log, where it was spawned 58 ms after the intro began. Not
  tried by itself, and why it wasn't made again isn't known.)
- The boss of a player who leaves while it is stunned fights on, or goes home first if it is far from there (seen at 41 m, not at 18 and 33 m), and
  waits until somebody comes into the arena.
- Falling rafts are simulated by each game: the same one can burst in one and fall through the ground in the other.
