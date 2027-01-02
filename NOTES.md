# How the game and the mod work

What can't be seen in the mod's code: how the game behaves, read in its own code or found out in tests, and why the mod does some things the way it
does. How to build and test is in [docs/DEVELOPING.md](docs/DEVELOPING.md). Whoever learns something more writes it into the section it belongs to,
and takes out what isn't so any more.

## The game
- Unity **6000.6.11f1**, IL2CPP (`GameAssembly.dll`), D3D12, URP. What the mod is made for: build 27552034, the first line of `src/qcmp/names.txt`.
- The gameplay is in `Assembly-CSharp.dll`, with the studio's `TryMyGames.*`. Also in there: ECM2 (moves the player), DOTween, UniTask, Addressables,
  Newtonsoft.Json, Unity's Input System, Steamworks.NET (`steam_api64.dll`), and the Anti-Cheat Toolkit's types for numbers.
- There is no mod loader for this build (BepInEx and MelonLoader didn't know its metadata, version 108, in December 2026), so the mod has its own: `version.dll`.

## Who decides what
- Each player's game runs that player. The world is the host's: a client's game does at once what its player does, tells the host, and is put right
  if another one was first.
- Robots, creatures and the boss run in the host's game, the others show what it sends. A robot or box that a player carries is that player's as long. What flies and rolls is simulated by each game itself.

## What is sent
- Unreliable `MsgType.Stream=20` (host relays) carries poses: sub-types 1 boxes, 2 robots, 3 creatures.
- How they are written is in Poses.cs (linkcheck reads them back): a rotation in 6 bytes. What a robot plays and carries goes
  along for half a second after it changed and then once a second, and so does a creature's id (random and longer than the rest):
  a client waits up to a second for the id of one it doesn't know. While someone is still loading, everything is in each packet.
- What goes to one player, or from a player to the host, in one frame goes out as one packet (`MsgType.Bundle=21`, Bundle.cs):
  with many friends nearly all that a host sends is what it passes on from the others. `Net.Frame()` in Mod.Tick is that frame. A
  new message needs nothing for it. Only a player's first Hello and the answers to strangers go alone.
- Wallet: the host sends each client its total every 2 s with the last reliable seq it had sent; a client with nothing in
  flight takes it (fixes float drift at huge amounts).

## Boxes, robots, creatures
- Boxes get net ids `(creator << 24) | counter`; the carrier owns and streams the pose, others hold it kinematic. A sale sets `Coins.Value` directly, so `WorldService.CompleteSale` sends the coin delta.
- Robots are keyed by Fnv32(SaveId); clients skip `Robot.Update/LateUpdate`, disable the NavMeshAgent and replay two animator layers.
- Mandragoras: `WorldService._mandragoras` stays empty; the live ones are the `Actor` of `_mandragoraSpawns` entries (key = save id, `runtime/<guid>`, random per machine). A connected client skips `WorldService.SpawnMandragoras` and creates the host's creatures with `SpawnMandragora(pos, GetClosestSpawnArea(pos), id)` from the stream. The game only activates creatures within 90 m of its own player, so the host makes `Character.get_position` answer with another player's place while a creature near them thinks (PlayerPlace.cs, Creatures.cs).
- Drones (Drones.cs): the game ships no `DroneSwarm` tool, but the air strike's ultimate (`AirStrikeUltimate`) releases a `CollectorDrone` per bomb. They
  fly in the game of whoever called the strike. `CarrotManagerBurst.CollectForDrone` takes loose carrots (never planted ones) past all other hooks;
  within it `ForgetDugUpCarrot` is called for each, before its field is counted in the drone's list. Each is told as `CarrotTaken`.
- What drones carry counts in their player's reported bag (`CaptureWithSales`) until they drop it as a box (`SpawnCarrotBoxAt`, also on
  `OnBeforeExitSave`). A save made meanwhile has a box for each load: a joiner removes those that aren't in `Ev.BoxTable`. Others see copies without a
  `DroneManager` (stream 8), which do nothing.
- A rake pulls carrots that already move without `SaveDugUpCarrot`: `PrepareRakeSlide` is hooked for that.
- What is made while the scene `Intro` is the active one belongs to it and is gone with it. A host's mandragora that came up on the client in that
  second stayed away for good (from one log: 58 ms after the intro began), so `OnCreatureStream` waits for the scene after it. Who joins has no intro.

## Boss, rafts, explosions, lever
- Boss (Boss.cs): the host runs it (with the same trick about the player's place as for creatures, another target every 8 s); clients follow phase, pose, animation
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
- The boss heals by eating carrots, without `SaveDugUpCarrot`, but only those of its own field. None are planted there: they
  all came out of it and are shared by id (Loot.cs).
- The boss of a player who leaves while it is stunned fights on, or goes home first if it is far from there (seen at 41 m, not at 18 and 33 m), and
  waits until somebody comes into the arena.
- Expansion (Expansion.cs): rafts, bridges, targets and wild exploding carrots are one-way changes, sent once by save id.
  A wild carrot that wakes is told too (whom it runs at, from where); each game runs the chase, that player's game says when it goes off.
- `WorldService.PlayExplosionVfx` has two overloads with the same effect (every caller read, build 27552034): with a normal for grenades and a
  raft that bursts when it lands (without sound), without one for exploding carrots, wild or the boss's. What goes off in one game is sent
  (`Ev.Explosion`); rafts and the boss's carrots go off in every game and aren't. `explosions_played` in the tests counts all of them.
- Falling rafts are simulated by each game: the same one can burst in one and fall through the ground in the other.
- Lever for lost carrots (Lever.cs): `WorldService.ReplantLostCarrots` plants what lies around, then the cargo of boxes and
  robots, then what is missing (`Pulled` - sold - pending sales - `GetCarrotCargoByField` - lying), then dead mandragoras. The
  others' carrots are added to that cargo. A carrot that is planted again can't be told by the carrot check, so the host drops
  everyone (`HostWorldChanged`) and they load the world again; the revision of what they had is raised, so that copy counts.
- The boss rests by having its component turned off: `BossEncounter` has an OnDisable (it ends the fight) and no OnEnable, and `CanTakeDamage` asks
  `isActiveAndEnabled` (read in its code).

## The game's map
- The map (`WorldMapScreen`, a tab of the HUD menu) draws an image for every enabled `WorldMapMarker` (static set `Markers`, filled by OnEnable/OnDisable).
  `UpdateMarkers` (`dcb`) does it, every frame but only while the tab is visible. It takes back images of marks that are gone, also of those that went while
  the map was closed.
- A mark shows if it is enabled, its `_requiredZone` is none or open, its object's scene is the layer's ("World", so nothing in DontDestroyOnLoad), and its
  position is in the layer's capture volume. Layers: surface, cave, Forgotten Island. Cave and island can be chosen once a field there is open.
- The images come from a pool and keep their children: never hang anything on one. The place is the anchor: (x, z) in the layer's `_worldBounds`, 0 to 1.
- Higher `_priority` is on top: player 100, robots 0. Sizes: player 24, robots 12, beacon 10. The canvas is 2560 x 1440.
- `_color` multiplies the picture, and `Marker_Player` is green already: marks in other colours need a white picture (MapMarks.cs draws its own).
- Waves: with `_pulseTexture` they have the mark's colour and grow to 8.4 times its size; with only `Pulse` they are always orange.

## Carrots: how the game keeps them
- `CarrotBitSet._chunks` is a `Dictionary<int, Chunk>` with `Chunk { ulong[] Words; bool Shared }`.
  `ReadBitSet` compares what it reads with the set's count and turns the check off when they differ.
- `SaveDugUpCarrot` on a carrot that is already dug up only runs `ForgetDugUpCarrot`: it takes it off `_savedDugUpCarrots`,
  the list the next save is made from. Always call it before `Chunk.RemoveAt` on a lying carrot (`TakeLying`).
- `RemoveCarrotAt` / `HarvestCarrot` don't mean "picked up": with a full inventory or a tool that can't pick up, the
  carrot is only launched. The mod follows such carrots (`FollowCarrot`) and tells the others once it's clear.
- Every pickup of a lying carrot, by a robot too, runs `SaveDugUpCarrot` (hooked). Robots also take carrots out of the air:
  then only `Robot.CollectCarrot(field)` runs, so `AirTick` looks which one is gone. A sell point that was just bought does the
  same for a few seconds, only in the buyer's game (`VacuumIntoSellPoint`), even to one that was launched in that very frame.
- Between a blast and the launch (`WaitingToLaunch`) a carrot is neither in a chunk nor in `_interactableCarrots`. It isn't
  gone: whoever asks what moves (`LooseMoving`) gets it too.
- `Chunk.LooseCount` is right for every carrot that lies around, with an id or without (checked on 8000 of them after
  random rounds): `LooseChunks` skips the chunks that have none, nineteen in twenty. The carrot check does so too, and walks
  a thirtieth of the others at each look, in case that count is wrong one day (it is logged then). All of them only at the first
  look in a world and when it puts something right.
- `Field.AddCollect` cuts off at the field's total, and `Field.Update` only counts the shown number up: hence `SoldOver` and
  `CountUnsold`.
- The game sells in one more place: a moving carrot below `WorldService.RespawnPlaneHeight` is paid and removed
  (`CullInteractiveCarrots`, every frame, without `TrySellDynamicCarrot`). Elsewhere than in the game that may sell it, it
  lies down there for 10 s (`Fallen`): if nobody told of it by then, the host is paid for it.
- Sales take half a second (`WorldService.BeginSale` to `CompleteSale`). A save has those under way in `PendingSales`, and
  `RecoverPendingSales` ends them while a world loads: paid, and added to the field's sold carrots. A joiner empties that list, as
  it gets the end of the host's sales as events (Join.cs).
- All that gives coins (every caller read, build 27552034): `CompleteSale`, `PlayCoinPickup` (chests, coin piles), and `EarnCoins`, which only the
  giant carrot and the luck of bare hands use; a blast that is replayed has no tool, so no luck. Keys: `AddKey` from field pillars (and loose
  keys, which this build has none of). Mandragoras: catching one. Ultimate points: the three kinds of stones and holes that take a mandragora.
  Each of them that is there once is settled when two players do it at the same moment (column `Twice` in Messages.cs).
- `StatisticsSave` also counts some of what the mod replays for others, so Tally.cs counts in hooks of its own, and only when `!_applyingRemote`.
  `RecordPlayerPull(pos, Tool)` runs once for each carrot, from `RemoveCarrotAt` (only when it is a pull) and `DigUpInRadius`; its count per tool needs
  a tool, and a replayed blast has none. A replayed dropped dig is no pull, but `RecordPickup(ToolType)` counts if the tool that stands in can pick up.
  Fields finished and chests opened for others count in every game. Robots pull and collect only in the host's game.

## Carrots: two players at once
- Each game simulates the rolling and flying itself, so a carrot can get into a sell point in one game only, or in several.
  One game may sell it, whoever dug it up or touched it last (the others have it in `FlungElsewhere`), and it tells the
  others at once (`CarrotSold`, CarrotSales.cs): the check would put it back, to be sold again.
- Two players who take the same carrot before they hear of each other (bag, robot, blast, sell point): `CarrotTaken` says who
  took it and what it was sold for, and the host's record `GoneForAll` says who was first (Taken.cs). The other one's game gives
  one of that field back (`CarrotLate`): out of the bag, or, when it is sold or in a box by then, its coins and one of the field's
  count (`CarrotUnsold`). All carrots of a field are worth the same, so it needn't be that very one.
- A client's bag report must come after what it took (`StoreInventory` tells that first), or the host would store a carrot it
  is about to refuse. `PlayerInv.LateSeen` says which refusals a report already goes without.
- A box that two players grab and sell within the delay is settled in the same way: `GoneBoxes` is the host's record of who had it
  first and what was in it, `BoxDespawn` says if it was sold. Every sale of a box (`SellPoint.TrySellBox`, `SellPoint.Interact`,
  `Robot.SellBox`) empties it with `CarrotBox.RemoveCarrots` before `DespawnCarrotBox`, so its contents are read there.
- `CarrotTaken` goes out at once, the bag up to 250 ms later. If the connection breaks between the two, or the host saves or pulls
  the lever there, the host puts the carrots into the bag it stores (`Unreported`). So a client must report after every pickup,
  also if the bag is the same again. Keys, mandragoras and the like: their report goes out with the event (`ChangesInventory`).
- Not settled: when the host quits while the news of such a clash is still on its way, the save has the coins of both sales.

## The carrot check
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

## Connection, Steam, updates
- A connection that is silent for 15 s (`timeout`) is kept until `hold` (120 s) if the player is in the world: `Peer.Away` at the host, `Net.Away`
  at the client, whose `Connected` stays true (`InTouch` is false). Events wait in the ReliableLink, which hands them on once and in order;
  streams aren't sent. Whoever gives up makes a new link and a new `_connection`, so that the other side can't go on by mistake: never
  keep a link when the other side has a new one.
- What an event is worth that comes two minutes late, after the others did the same or the opposite, says the column `Gap` in Messages.cs.
  Both sides say in `Back` how far they had got: up to there an event is `Net.Late`. A `Skip` that is late doesn't count, as nobody knows
  for the first 15 s that the line is cut. An ack overtakes the events before it that had to be sent again: so the client's has its own
  last event in it, and the host says back (`SayBack`) whatever the client said before it had heard all from the break (`UnawareUpTo`).
- The address of a player who is away proves nothing, as a router may hand it on: only `Back` with the number of the connection does.
- After that, or if the host restarted or changed its world: Welcome carries a random host session id. The client keeps playing, says Hello
  every second, and when welcomed again goes back to the main menu (`StateService.LoadMenu`) and loads the host's world again. What it did
  since is undone. A player who goes to the main menu leaves the session (Session.Tick). With role = client in qcmp.ini the world is
  requested again instead (its copy on disk is stale).
- Tests that share their games run with `hold` 0. One about a crashed host needs `_tune(ctl, hold=120)` to be like a real game.
- For the tests: `sim_loss` only loses what one game sends. To cut a line both ways, tune both.
- Steam takes whoever loses the connection out of the lobby and doesn't put them back. If others are in it, one of them owns it then; with
  the last one it ends. So `Lobby.cs` puts the host back into the same one, or makes a new one and tells the friends (`Ev.Lobby`). Who joins
  checks that `host_id` is a member, not that it is the owner. Clients leave when the host says goodbye, or can't be reached and has been
  missing from the lobby for 60 s. `Application.Quit` is hooked to say goodbye.
- Only a lobby's owner can set its data. After the host is back in a lobby that a friend owns, the host can't change it any more.
- The game calls `SteamAPI.Init` once at its start and never again (`SteamRuntimeModule.InitializeAsync`). If Steam wasn't there then, the
  game has to be started again. By that code the same goes for a Steam that was closed meanwhile (not tried).
- Steam's documentation says `m_bKickedDueToDisconnect` is unused, its header says it is always true: don't rely on it.
- `mp_lose_lobby` (control port) leaves the lobby behind the mod's back, to try all this with one account.
- A friend whose host stopped can host that world from the pause menu, without loading it again: then only `SessionEnds` and
  `SessionStarts` (Forget.cs) come in between. Until 1.0.2.4 `FlungElsewhere` was left over there, and nobody could sell those carrots.
- Steam takes every program that a game starts for a part of it (`logs/gameprocess_log.txt` in Steam's folder: "adding PID ... as a tracked
  process"), and doesn't start a game it has as running. So "Update now" has Explorer start the setup: that is no child of the game.
- The mod itself brings an old qcmp.ini up to date (`OldFiles.Settings`), also for who unzips it by hand. Pre-Steam files (role = off,
  name = Player) are written anew and kept as qcmp.ini.TIME.old; any other only gets what is new at its end. `qc.py package` makes the zip.

## Grenades of the others
- Every grenade starts in `GrenadeProjectile.Launch(velocity, tool, radius, isCluster, lifetime, onExplosion)`: the launcher's, the three it splits into, and
  the bombs of an air strike (told apart by the tool's class). It has no drag and goes off at the first contact after 0.05 s. In water it only sinks with
  a splash, and no explosion is told.
- Unity's physics change the speed first, then the place. After time t the fall is g*t*(t + 0.02)/2, not g*t*t/2: 0.36 m more after 3 s.
- `GrenadeLauncher_Fire` is a 2D sound: played "at a place" it is equally loud everywhere. A clone of the `SoundEffect` with `Is3D`, `MinDistance` and
  `MaxDistance` set works with the same `AudioService.PlayAt` (read from the code, not heard yet).
- To clone a game object for its looks only, instantiate it under an inactive parent so that no script awakes, then `DestroyImmediate` the scripts first, then
  colliders and Rigidbody.

## Boomerangs and planes of the others
- The boomerang has no method that is only called when it hits something. `Throws.cs` sees it in the fields: `_homingDistance` starts again, or
  the direction jumps while `_ricochetDistance` runs, or it returns before `_pathProgress` reached 1.72.
- `Boomerang` adds a boomerang to its set before it calls `Launch`, so `CountInHand` is already right in a hook on `Launch`.
- The bombs of an air strike are `GrenadeProjectile`s and come through the same `Launch` as the launcher's. Only the tool tells them apart.
- `AirStrike_Press` is a 2D sound. For another player's, clone the `SoundEffect` and set `Is3D`, `MinDistance` and `MaxDistance` (`Copies.InWorld`).
- Copies of what flies are made, limited and removed in one place, `Copies.cs`. They never touch the world.
- The game's own flight code can run outside the game, as in initcheck: load `GameAssembly.dll`, add own internal calls for Transform, Physics
  and Vector3, and call the method on an object with its fields set. That compares a port with the original in seconds.

## The others' tools, heard and seen
- A tool hits only in the game of the player who holds it: `Tool.OnHit`. `ToolEffects` has the hook and counts there; whatever else needs it
  goes through that one. `PlayerState.Work` takes it along with the position: bit 7 the tool runs, bit 6 the last hit had a carrot, bits 0 to
  5 the hits, round and round (ToolWork.cs). A hit whose packet is lost shows in the next one.
- All tools of this game's own player are there from the start, also those that aren't bought yet: clips, particles and the mixer group
  come from them. How loud it is, is worked out in the mod, and Unity only adds from which side it comes.
- The game never plays the whoosh of fork and rake: `ToolAnimationEvents.PlaySound` looks for "Whoosh", and the source is called "AS_Whoosh".
  So the others' have none either.
- `CarrotPickupBatch` draws carrots that fly to a Transform: `FlyTo`, then `Animate(dt, true)` once a frame, `Dispose` at the end. It keeps
  a group for each target, so there is one lasting Transform per player.
- `AudioService.PlayCarrotPull` limits itself, and is silent beyond 24 m.
- Tools and their particles are on the layers 0, 3 and 13.

## Pointing at places
- The game aims through the static class `bn` (our name `PlayerAim`): `bym(Camera)` is the ray through the crosshair, whose height depends on a setting.
  The camera is `Game.get_Camera()`.
- `<Mouse>/middleButton` is only bound in the map's UI ("MiddleClick"); mouse buttons 4 and 5 are bound nowhere.
- `Game.get_Audio()` is the AudioService (`e`); `fu(name, false)` plays a SoundEffect by its asset name, in 2D. Short ones: Confirmation, Notification,
  TabSwitch, MapReveal.
- Raycasts: robots (layer 22) and a lying propeller have trigger colliders only, and carrots in the ground have none. Layers 12 and 20 are invisible walls.
- Sorting orders: the game's in-world overlay is -100, loading screens 100, "Passage darkness" 26000. Ours: marks -101, chat, contest and wheel 29000.
- `Ev.Ping` is `Joining.Now`, not `Drop`: anything but Now raises `_messageNo`, and the carrot check then takes its look for old. `Pings.Receive` leaves it
  out while loading instead.

## The harvest contest
- `ContestNode.cs` has the rules, `Contest.cs` the game side, `ContestUi.cs` the display and the page. A message says what is left, never a time of
  day. The client keeps the earliest end it was told (the quickest message is the most exact) and takes a later one only if it is more than 5 s off,
  as after a PC slept.
- Its list goes by `Peer.PlayerId`, as ids 1 to 16 are reused. A client whose connection is new goes on from the sum the host has for it
  (`_before`), and counts its own from when it is in the host's world.
- `Ev.Contest` and `Ev.ContestCount` are `Gap.Skip`, and each has all there is to say. Whoever was away when it was stopped isn't told: the display
  goes after 10 s without a message (`SilentMs`).
- Without `Groups.Tally` there is no contest, as `Tally.Harvested` stays 0 then.
- `Menu.NewCanvas` makes the canvas for anything shown while the player walks around (chat, contest).

## Pages and marks that the mod draws
- The game draws its menus at 0.9 of 2560 x 1440 (UI scale), fitted by height: `MenuUnit` is 1/0.9. Canvases of our own are 1440 high.
- The card that one sees of a Settings page is `Scroll View/Viewport/Content`.
- `AutoScrollChild` on a button makes a list follow the keyboard and the controller (only `AxisEventData`). It finds its `AutoScrollRoot` itself.
- `BonusPanel._content` is the list of bonuses at the right edge of the screen; the contest's card stays below it.
- Chinese, Japanese and Korean lines are about 1.45 times as high as the letters are big; a text set to Ellipsis drops a line that is higher than its box.
- The map multiplies a mark's picture with its `_color`, and the waves of a place that somebody points at take that colour.

## Other versions
- A game says its protocol number first: in `Hello`, and on Steam in the lobby's `proto`. With another one the host answers
  `Reject`: its own number and its version in words. All versions so far show that text ("... has multiplayer mod version X ..."),
  so X also says where the version is from: an original 1.0.2 tells its player to run "the newest QCMP-Setup.exe", and that one
  brings the original again. 1.0.2 to 1.0.2.2 take anything behind the version for a list of mods.
- This fork's numbers start at 101, the original had 17 in 1.0.2. Who is in the same version but may not come in (password, other
  mods, removed, full) gets `TurnedAway` with the reason.
- Files: only OldFiles.cs knows the forms of older versions. It rewrites a file the first time it is read and keeps the old one
  beside it (`qcmp-players-<run>.json.<time>.old`). That one is the only file that changed since 1.0.2.

## Saves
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
- Clients redirect only `World*` save files (own settings/achievements/NG+ stay); `save_dir` redirects everything
  (`save_all = 0` for the world-only mode in tests), also with role = off.
- `World.bin` has the run's Guid in it as 16 raw bytes, once, and `TotalPlaySeconds` as a raw double. That is how WorldCopies.cs knows
  on another thread, without the game's code, whether a file is that world at that save.
- Steam Cloud takes `World.bin` along, but not `qcmp-players-<run>.json`.
- The game refuses to write over a world file that it didn't write or read itself. `Saves.Seen` keeps the hash for each path, which is why a world
  can move to another folder and come back in one run (CarryOn.cs).
- `FileRecovery.ArchiveAndReset` is only used by the main menu's "can't read this save" screen (`MenuScreen.RetryAsync`), not by New Game, which
  `LoadWorldHook` sees (mode other than 0), about 1.7 s after the Menu scene is gone. So saves must not be redirected in `ResetHook`: that would put away the player's own save.
- New Game asks whether to replace the save that the game read last, not the one in the folder that saves go to by then. So while a friend's
  world is being opened its two buttons do nothing (`NewGameHook`), and never save over the player's own world without that question.
- `qcmp-players-<run>.json` has `world_of` if the world is somebody else's and may be gone on with. Ids in there that begin with `#` are hashes and
  become real ones again when that player joins (`KnowAgain`).
- The game reads World.bin at its main menu, and Continue loads that from memory. `FileRecovery.Write` refuses if the file isn't the one that
  was read last. So after World.bin was replaced, `SaveService.TryReadWorldAsync` has to run again on the same object; then it loads and saves.
  It sets `_worldReadFailed` only at its end: set to 1 before the call, 0 means that it was read.
- `FileRecovery.Read`: a World.bin that can be decoded always wins over `.recovery`. One whose `Version` is above `StorageSettings.SaveVersion`
  counts as one that can't, and the game puts the newest older state in its place.
- NTFS keeps the order of renames only within one volume, and flushing a file doesn't make a later rename durable. The game (with the mod's
  copies) and the saves can be on two drives: after a power cut either can be further on. So never delete a leftover before its bytes are
  found somewhere else (`Restore.Settle`, `WorldCopies.Complete`).
- `MenuScreen._checkingSaves` = 1 blocks Continue, New Game and New Game+, but not a "replace save?" that is open already.
- Steam Cloud has only `Game/World.bin`, `Game/Global.ns.json`, `Game/NewGamePlus.bin` and `Platform/Achievements.u.json` (from its log): down at
  the start of the game, up when it has ended. `.recovery` and the players' files of the mod aren't among them.

## Scrambled names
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
- A part of the mod that may be missing (Groups.cs) must not lend anything: what its Init looks up is 0 for everyone else when it is off.
  `harness/forgetcheck.py` finds that. `Groups.Start` only works between `Hooks.Collect` and `GoLive`: without Collect every part counts as off.
- `QCMP_SPOIL=Class.name=other,...` has the mod look for another method or field, as after an update. It needs the class, because several have an `Open`.

## Reading the game's memory
- il2cpp's image only lists generic classes as such (`ToolUpgrade<T>`). Those that code was made for (`ToolUpgrade<float>`) are only found as
  the parents of others.
- Coins, carrots and keys are ObscuredFloat/ObscuredInt (Anti-Cheat Toolkit): only read and set them through the
  stat's Value/SetExact. The game's code uses none of the toolkit's detectors.
- Where the game's arrays, texts, Lists and Dictionaries and Unity's NativeLists have what is in them is written down in Il2Cpp.cs only. Look up
  a field that holds one with `ListField`, `TableField` or `NativeListField`: they compare its layout and types at the start, and the mod
  doesn't start if they are others. `initcheck` lets the game's own code fill some and reads them.
- A place in a Dictionary that was freed by a removal has the hashCode -1 in this game, and its `next` is the next free place (newer .NET marks
  `next` instead). A number that was its value is still there.
- `Sync.Inventory()` reads `WorldService.Inventory`: FindAnyObjectByType sometimes returned nothing right after a load.
- Making a hook live stops all threads of the game, 45 ms each time: at the start they all wait for `Hooks.GoLive`,
  and then those of each player mod. The hooks of a mod that failed are removed, not just off: "all" would turn them on.

## Loading a world
- `StateService.IsTransitioning` is true from New Game, Continue or `LoadMenu` until the player can do something, which includes the intro and sitting
  down on the chair. Meanwhile the game ignores the next such call without a word, and so does the main menu while `MenuScreen._checkingSaves` is set. The control
  port's `state` has both as `busy`: the tests wait for that and no longer for a time that is long enough.

## Controllers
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
