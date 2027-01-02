# Changelog

## 1.0.2.6 (unreleased)

**Everyone needs this version.** It doesn't play together with older ones.

- New: a harvest contest. The host starts it on the Multiplayer screen, for 3, 5 or 10 minutes, as soon as a friend is there. After a
  countdown everyone sees the time left and the ranking at the right edge of the screen, and at the end who got the most carrots out
  of the ground. Whoever joins later takes part from zero, whoever leaves stays in the ranking. It's only for fun: there are no prizes.
- New: **This evening** on the Multiplayer screen shows what each of you did since the session began: carrots pulled out, collected and blown
  up, coins from sales, mandragoras, emotes, the way walked, and what the robots did. Whoever leads in something gets a title for it.
  Everybody has a mark in their colour with the first letter of their name, here, in the contest and where you point at something.
  Who leaves and comes back goes on counting, and the page stays until the next session, also at the main menu.
- New: your friends are on the game's map, each with an arrow in their colour that shows where they look, and their name, which stands
  where it covers nobody else. Your own mark says that it is you. As with everything on the map, you see them on the layer they are in:
  the surface, the cave or the island.
- New: point at a place. Press the middle mouse button, and for 8 seconds everyone sees a mark in your colour where you looked, with your
  name and how far it is, through walls and from afar, and on the map. If several of you point at the same place, you see all their
  names, one above the other. Change the key in the game's Settings, at the bottom of the Controls
  tab, or with `ping_key` in qcmp.ini. With a controller choose **Point here** on the emote wheel.
- New: you see and hear your friends fire the grenade launcher, and their grenades fly through the air until they go off. Before, there
  was only the explosion.
- New: you hear and see what your friends do with their tools. The fork and the rake hit the ground with a thud and a puff of dust, the
  vacuum hums and whirls, and the carrots fly to whoever takes them. It comes from where they are, quieter with the distance and always
  quieter than your own tool. The game's volume settings go for it, too.
- New: **Copies of your world**, in the main menu under Multiplayer. Choose one of the copies that the mod made: you see when
  it was made and how long had been played, beside the world you have now, and with one more press it is your world again. The world you
  had is copied first and is on the list too, so you can go back to it. Your friends keep what they have collected since. Before, you
  had to close the game and copy the files yourself.
- New: you see your friends' boomerangs fly, bounce off walls and come back, and their hand is empty meanwhile. The plane of an air
  strike flies over for everyone, with its engine and its falling bombs.
- When the host's Steam loses its connection for a while, everyone played on, but new friends didn't find the game any more and
  invitations led nowhere. Now the host's game goes back into its Steam lobby by itself, or makes a new one and the friends come along.
  Who is in the game notices nothing. An invitation from before leads to the friend's present game, if Steam says whose it was.
- Who tries to join while Steam has lost the host for a moment is told so, rather than that the game has ended.
- A host who can't be reached counts as gone a minute later than before. So friends still come back by themselves if the host's PC slept or
  had no internet for up to about three minutes.
- Fixed: hosting or joining that was cancelled before Steam had answered could leave you in a Steam lobby that nobody plays in.
- Fixed: an invitation to another game that you accepted while yours was still looking for a host it couldn't reach was ignored.
- Friends who play together are one line in the list of games to join, not one for each of them.
- The drones of the air strike's ultimate (Cleanup Crew) are shared: everybody sees them, and what they collect is there once. Before,
  carrots that a friend's drones had collected came back and could be collected again, and if somebody joined while the host's drones
  flew, what those carried was there twice.
- Fixed: a carrot that was still flying or rolling when a player raked it ended up in different places for different players, and that
  player couldn't sell it. The same if two players raked the same carrot at once.
- Fixed: if boxes lay on a heap, whoever joined could have two of them mixed up, each with the carrots of the other.
- Fixed: if the power went at the wrong moment while you took back a world that a friend had gone on hosting, and the game and your saves are
  on different drives, the copy of the world that was replaced could stay unfinished, and the mod deleted it the next time. Now it gets
  finished when the game starts, and nothing there is ever deleted.

## 1.0.2.5 (2027-01-01)

**Everyone needs this version.** It doesn't play together with older ones.

- A friend whose connection is gone for up to two minutes plays on in the same world when it is back: no main menu, nothing is
  loaded, and what each side did meanwhile then arrives at the other. Before, after 15 seconds the world was loaded again, and what
  the friend had done was undone. `hold` in qcmp.ini sets how many seconds, 0 turns it off.
- Fixed: if a player left while a carrot they had knocked loose still rolled or flew, no sell point took it until somebody touched it.
- If a version of the mod for a new version of the game can't do one thing yet, the rest still works. That can be the boss, elevators,
  propellers or the beacon. The Multiplayer screen says what is missing. Without the shared boss it rests while friends are in the game.
  You play together with everyone whose mod can do the same; others are turned away and told what differs.
- New: a friend can go on hosting your world when you stop or your game crashes, with what everyone had, and you can take it back
  later. Allow it under Options, **Friends may go on hosting** (`friends_may_host` in qcmp.ini): it is off unless you turn it on.
  Nobody's own save is touched without asking, and a copy is made before one is replaced.

## 1.0.2.4 (2027-01-01)

**Everyone needs this version.** It doesn't play together with older ones.

- The emote wheel works with a controller: up on the D-pad opens it, a stick points, A chooses, B closes, LB and RB turn the
  pages. The same button agrees to a high five or a hug. `emote_button` in qcmp.ini sets another one.
- When carrots differ between two players' worlds, that is usually put right after 2 to 3 seconds instead of
  10 to 20. With a slow line, or where many dig at the same place, it can take up to 10.
- Fixed: a box of carrots that two players grabbed and sold at the same moment was paid twice.
- Fixed: a carrot, key or mandragora picked up just before the connection broke could be lost. It is in your bag when you come
  back, also if the host saved or pulled the lever for lost carrots at that moment.
- Fixed: coins that were paid twice stayed when the host pulled the lever for lost carrots right after that.
- Fixed: the coins of the giant carrot were paid twice when two players pulled it out at the same moment.
- Fixed: whoever joined saw and heard every grenade at once that had gone off while their game was loading.
- Fixed: an exploding carrot of a field that one player set off just vanished for the others. Now they see and hear it go off.
- Fixed: the flash of a falling raft was drawn once per player, one on top of the other.
- Fixed: if you went on alone in a friend's world and then hosted it, carrots of the others that flew or rolled into a sell point
  weren't sold.
- New: **Update now**, the last line of the Multiplayer screen. It downloads the newest version; then the game closes, the
  update is installed, and the game starts again. Your world is saved first, and a host with friends in the game is asked before.
  The mod asks GitHub once per start whether there is a newer version, when you open that screen. Turn it off with
  `update_check = 0` in qcmp.ini, or under Options.
- Settings that are new in a version are added to the end of your `qcmp.ini`, with what they do. Before, only a new file had them.
- While you type in the chat, an address or a password, a controller no longer moves your player or the menu. B closes the line.
- If the mod can't compare your carrots with the other players' any more, the chat now says so, and what to do.
- After an update of the game that the mod doesn't know, its message asks whether to look for a newer version. Yes opens the setup,
  which also says so if there is none for your version of the game yet.
- New: **Pack the logs for sending**, under Options. It puts the logs in a zip on your desktop, for whoever looks into a problem:
  without names, IP addresses, Steam numbers, your Windows user name and the chat.
- The log says how often a connection was away for more than 15 seconds, and for how long.
- The setup only downloads from GitHub's own servers, and only files of this project's releases.
- New: when you host, the mod first copies your world, as it was last saved, to `QCMP\world-copies`: the last ten stay, and the
  first of each day for a week. The README says how to put one back.
- For mod makers: `find_method` gives a chest's, gate's or robot's own `GetName`, and the player's own `GetRotation` and
  `SetRotation`. It gave those that Unity or the movement code have under the same name.

## 1.0.2.3 (2027-01-01)

**Everyone needs this version.** It doesn't play together with older ones or with the original mod. Whoever has another one is
told so and where to get this one, and the host sees who couldn't join (by IP address). Worlds, inventories and settings stay.

- When two players grab, pull or sell the same carrot at the same moment, only one of them gets it now, and the field counts it
  once.
- Fixed: a carrot that rolls or flies into a sell point, or falls out of the world, is paid once and is gone for everyone, also
  while someone is joining.
- Fixed: carrots that a newly bought sell point sucks out of the air are gone for everyone. They used to stay in the other
  players' worlds for some seconds.
- Less network traffic with many players: with 16 friends the host sends an eighth of the packets and about half the bytes.
- A full game now says that it is full.
- If the mod can't start, a message now says so, in your language: the game runs normally without it, your saves are fine, and
  where the log is.
- There is a setup for this version too: QCMP-Setup.exe installs it over any other version, keeps your settings, mods and saves,
  and gets its updates from this fork.

## 1.0.2.2 (2027-01-01)

Plays together with 1.0.2 and 1.0.2.1.

- The carrots knocked out of the boss are now always there for everyone, and each can be picked up once. The setting
  `boss_carrots` is gone; the line can stay in qcmp.ini and does nothing.
- Fixed: now and then a carrot that the boss's exploding carrots had dug up in one game stood in the others for up to ten
  seconds more.
- Fixed: a carrot knocked out of the boss could disappear for the others, and stay behind for one player, when a blast hit it.
  Whoever joined at that moment never got to see it.
- Fixed: a sale was lost if a friend's connection broke just while it went through: the carrots were gone without their
  coins.
- Hosting over IP for many friends costs the host less time per frame.
- No more small hitches while the pause menu, the map or a shop is open.
- If the mod can't start properly, the game now runs without it, with your normal saves.
- For mod makers: the hooks a mod makes in `qcmod_init` go live in one step once it has returned 0, so the start is shorter.

## 1.0.2.1 (2026-12-31)

Plays together with 1.0.2, but everyone needs it to have all of this. Made in the fork Tobiti/quadrillion-carrots-together;
most of it is offered to the original as pull requests.

### Security

- What other players' PCs send is checked before the mod uses it, and so is the world a host sends. Play only with
  people you trust all the same.

### Coins, keys and carrots

- When two players buy, open or feed the same thing at the same moment, it is paid once.
- Fixed: coins from a chest or a coin pile were gone after two seconds if a friend of the host opened it.
- Fixed: after a lost connection or a crash of the host, a key could be spent although its gate was closed again. What
  you picked up last before a crash of the host is still yours, and what you used up since its last save is yours again.
- If a friend doesn't come back, the host can take over their carrots, keys and other things: in the world, on the
  Multiplayer screen.

### The same world for everyone

- Fixed: a player who joined just while the host's game was saving could get a world in which the last moments were
  missing or counted twice.
- Fixed: carrots that were just being sold while a friend joined counted twice for them, and a field could be done too early.
- Fixed: robots that were asleep in the host's world could be awake for a player who joined.
- Fixed: while a friend carried a robot, all the others stood still for them.
- Fixed: joining could send an elevator back to where it was when the world was saved.
- A carrot box no longer freezes in the air when two players grab it at the same moment.
- Fixed: a box in a robot's hands stayed invisible in a friend's copy of the world after the session.
- When two players place the beacon at the same moment, everyone sees the same one, where the robots go.
- A field no longer completes itself while many of its carrots still lie around or are carried: only carrots that are
  really lost count as sold.
- Fixed: a mandragora hit by another player also came up in the games of players far away from it.
- Fixed: once in a while a carrot that friends had dug up was never dug up in the host's world.
- Fixed: a carrot a robot caught in the air lay around in the other games for some seconds, and one hit by a second blast
  could be missing there as long.
- Fixed: the boss stood still for a player who left the host's world in the middle of a fight. Beaten in mid-jump, it no
  longer stays in the air.

### Crashes and errors

- An error inside the game no longer leaves the mod half working or crashes it later: it is only a line in the game's
  log, as without the mod.
- Fixed a possible crash after playing for a while with other players' figures (or your own body) in sight.
- Fixed a rare possible crash after joining, after a robot couldn't be picked up, or in the boss fight.
- A mod without a DLL that crashes the game while its pictures, models or sounds are put in is now off at the next
  start, like mods with code.
- Mods with pictures no longer take more memory with every change of world.
- Fixed: keyboard and mouse could stay off after an error in the chat or the menu.
- Fixed: the emote wheel could stay open, or miss a press, after switching windows with the key held.

### Faster start

- The game no longer stands still for some seconds at the start while the mod sets itself up (5.6 s here, now a tenth of a
  second).

### Smoother

- Looking for the pause menu took 2 to 4 ms of every tenth frame while playing. Now the mod looks only when it may be there.
- Looking for carrots that lie around, which happens all the time while friends blow up fields, takes hardly any time now.
- The whole mod is compiled for speed now.

### Less traffic

- Robots that stand still need far less upload.
- Boxes that lie around need less upload.
- Harvesting in a friend's game no longer waits for the inventory file to be written.
- Steam: no growing delay with many players and few frames.
- Lost packets no longer hold up what others do for seconds: with 5 % lost it is there after 0.1 s instead of 1.3.
- Fixed: a friend could be called "player2" for the whole session.

### New for the host

- Games hosted by IP address can have a password: under Host a game, or `password` in qcmp.ini.
- The host can remove a player, and let them back in: on the Multiplayer screen.
- New setting `boss_carrots` (off at first, also on the Options tab): the carrots a hit knocks out of the boss are there
  for everyone, and each can be picked up once.
- The lever that replants lost carrots now works with friends in the game: what they carry is left alone, and they load
  the changed world again. Only the host can pull it.
- The boss's health counts only players who are in the world, and the host can set from how many players on it stops
  growing (`boss_players`, or on the Options tab).
- New setting `skip_intro` in qcmp.ini: a new game starts without its intro.

## 1.0.2 (2026-12-28)

Plays together with 1.0.1, but everyone needs it to see the exploding carrots.

- Fixed: a mandragora woken by another player could stay invisible, or asleep in the
  ground, for the others.
- Fixed: an exploding carrot of the fields woken by a player only ran in that player's game. Everyone now sees it run
  at them, from the same place.

## 1.0.1 (2026-12-28)

Everyone needs this version: it doesn't play together with 1.0.0.

- Fixed: the objectives at the top of the screen only counted what you did yourself. When another player took the key or
  opened the gate, yours stayed there for good. They now go on for everyone, and a saved world that is stuck goes on by itself.
- Fixed: going to the main menu from a friend's game loaded that game again, over and over, so you could not quit. It now
  takes you out of their game; join again from the Play tab to come back.
- Fixed: collectables, tools lying around (air strike, boomerang), zones entered for the first time and the giant carrot
  were only taken, open or pulled out for the player who did it.
- Fixed: pulling the lever that replants lost carrots took the carrots the other players carry for lost ones. It now only
  works while the host plays alone.
- Pulling carrots by hand looks new. Others see you squat, bend down and pull with one paw after the other; in first person
  your paws no longer go into each other.

## 1.0.0 (2026-12-27)

The first version of **Quadrillion Carrots Together**, which counts from 1.0.0 again. It is made on top of XEDGit's
multiplayer mod 1.1.4, whose versions are listed below.

For game build 27552034 (2026-12-20). Everyone needs this version: it doesn't play together with XEDGit's.

- New: the December 2026 expansion is shared: falling rafts, balloon bridges, targets, exploding carrots and the island's
  boss. The boss goes for every player in its arena, and each player after the first multiplies its health by 1.5.
- New: the mod and its setup in the 13 languages of the game. The mod follows the language chosen in the game, the setup
  that of Windows.
- New: mandragoras live around every player, not only around the host.
- New: **Mods** in the Multiplayer panel, a small mod loader. Put .zip mods in `QCMP\mods`, turn them on or off in the
  main menu, without a restart (only turning off one with code needs it). In a game they are locked. They must be made
  for this loader (docs/MODS.md); BepInEx mods don't work. A new or changed mod is always off until you turn it on.
- New: mods can replace the game's pictures, models and sounds with ordinary PNG, OBJ and WAV files, without any code
  (docs/MODS.md).
- New: mods can add emotes with a text file: movement, sound, what the players read, alone or with another player. The wheel
  makes as many pages as they need, and **Try an emote** on the Character tab shows each one.
- New: mods with code can send messages to the same mod in the others' games, and use the chat, keys, sounds, emotes,
  the players' names and positions, and a folder of their own (docs/MODS.md, version 2 of the API).
- New: the host only lets in players who run the same mods. Anyone else is told which ones are missing, turned off,
  different or too many.
- New: **Easy, Normal or Hard** in one go, or your own mix of the gameplay options below.
- New: **Options**, saved in `qcmp.ini`. Gameplay options, off unless you turn them on: coins
  earned, prices (upgrades, robots, sell points), tool damage, mandragora toughness, player speed and robot speed. In
  multiplayer the host's values count for everyone. Coins won or saved this way stay in the host's saved world.
- New: emotes. **B** opens a wheel to wave, dance, clap, laugh, sit, look sad or give a thumbs up. With a player in
  front of you, also high five, pat, hug, and give them up to 10 of your carrots. The game's Settings, Controls tab,
  changes the key; "Emotes and interactions" in the options turns it all off.
- Fixed: hosting a world that had been saved since the game started could forget the other players' stored inventories,
  and hosting two worlds in a row could mix them up.
- New: other players are animals in farm clothes (cat, rabbit, wolf or lynx, each as a male and a female) that walk,
  crouch, jump and play the emotes, as tall as you are: their eyes are where yours are. Arms and legs bend,
  feet stay where they step, also sideways and backwards, and ears and tails sway. The
  **Character** tab changes yours: its coat, hair, clothes and accessory, with a preview; the others see it at once.
- New: you see your own animal in first person, alone or with friends: both paws hold the tools, you see your own
  emotes, and its body is there when you look down. Cutscenes stay as they were. "See your own body" in the options turns it off.
- New: the most players in a game you host (2 to 17), and switches for the names above players and for the chat.
- Changed: a **Multiplayer** button in the main menu and the pause menu opens a screen that works like the game's own
  Settings, with tabs to play, for the difficulty, options and mods. It replaces the panel in the corner.
- Fixed: a robot given a propeller stayed on the ground for everyone but the host until someone moved it, and its blades
  then stood still.
- Fixed: a friend's hits on a mandragora only counted with grenades. Now every tool's hits reach the host.
- Changed: a Steam game now takes up to 17 players by default (it was 8); lower it in the options.
- Faster: events between players cost less time and memory, and finding a carrot in the world is several times quicker.
- Fixed: going back to the main menu after a friend's game could crash if you had a save of your own.
- Fixed: a host who loaded another world while friends played mixed the two worlds, and a friend who had started a game
  of their own while waiting could mix it into the host's. Now everyone ends up in the host's world.
- Fixed: robots, boxes and propellers in the hands of someone who left stayed stuck, and a carrot that a blast threw at
  a sell point was paid once per player.
- Changed: after a game update that this version doesn't know, the mod says so and stays off instead of guessing.
- Fixed: a box that a robot picked up stayed on the ground for the other players, and whoever carried that one was stuck
  with empty hands once the robot sold it.
- Fixed: a mandragora dug up by a friend scared the host instead of the friend, or nobody.
- New: the setup has a window of its own: it shows the version you have and the newest one, downloads that from GitHub,
  repairs or uninstalls the mod, and lets you choose the game's folder. The same setup is good for every later version. It
  starts in the language of Windows, with a list to pick another, and has links to the game on Steam and to this page.
- Fixed: the setup no longer replaces or deletes a `version.dll` that belongs to another mod, and can uninstall when the
  game itself is already gone.
- Safer: a hostile host or player can no longer overwrite .json files, pass for someone else, break the wallet with an
  invalid amount, or make the game use up its memory in the ways we found.

## XEDGit's multiplayer mod

### 1.1.4 (2026-12-16)

For the game's December 2026 update (the free expansion). Everyone needs the updated game and this version. Coming from
1.0.13, this release also has everything under 1.1.0 to 1.1.3 in the changelog: it works with the updated game, players'
names float above their heads, the freezes while friends harvest are fixed, and your own save is better protected.
The full in-game test suite hasn't been run on 1.1.4 yet. What the expansion adds (the island's boss, falling rafts,
balloon bridges, challenges) isn't shared between players yet.

- Fixed: carrots that only some players could see.
  - Hitting a loose carrot with the fork, or with a full inventory, only pushes it, but the others were told it had
    been picked up. Now they see it land where it landed for you.
  - A carrot a robot left lying on the ground disappeared for the other players.
  - A carrot that came out of the ground in an explosion for one player could stay planted for another.
  - Carrots friends had picked up were still in the host's save, so a player who joined later saw them.
- New: every 10 seconds the games compare their carrots, and a player's game puts right what stays different from the
  host's. What it fixes is in the log ("carrot check").
- Fixed: one mandragora could be caught once by every player, because the others often weren't told it was gone. Now
  it's gone for everyone, and if two players catch it at the same moment only one keeps it.
- Plays together with 1.1.0 to 1.1.3, but only fixes things between players who all have this version.

### 1.1.3 (2026-12-16)

- Every player has a colour (orange for the host, then blue, green, red, purple, yellow, cyan, pink). Their name
  shows in that colour in the chat, and floats above their head in the world, turned towards you and a little bigger
  the further away they are. Shirts and caps use the same colours.
- Fixed: after sending a chat message the chat jumped down and the "Say: ..." line stayed behind on top of the
  messages. The typing line now goes away when the chat closes, and the messages stay where they were.
- The setup can update the mod also when a leftover game process still holds the old files (it stopped with "Windows
  didn't let the setup write to the game folder", even as administrator).
- Plays together with 1.1.0 and 1.1.1, but only players with 1.1.2 or newer see the names.

### 1.1.1 (2026-12-16)

- Fixed: short freezes twice a second while others harvest carrots. Carrots a friend picked up that hadn't landed on
  your side yet were looked for one at a time, each time going over every carrot in the world; now all of them are
  looked for in one go. Plays together with 1.1.0.

### 1.1.0 (2026-12-15)

For the "Free Expansion" version of the game (December 2026). Everyone needs 1.1.0 and the updated game: it doesn't
work with the older game, and older mods can't join.

- Works with the game's December 2026 update, which renamed most of its internal functions and changed how it keeps
  coins, carrots and keys (1.0.13 stopped while starting, so there was no multiplayer).
- Your own save stays separate from a friend's world with the game's new way of saving too, and the mod now also blocks
  any write to it while you're in a friend's world.
- The pause menu keeps the world running for the others also where the game uses its new way of pausing.
- Explosions shown for others make a sound only when they did for whoever caused them.
- Not shared yet: what the expansion adds (the new island's boss, falling rafts, balloon bridges and challenges).

### 1.0.13 (2026-12-08)

- Fixed: friends of a host digging lots of carrots got long freezes (seconds at a time). For every carrot dug by
  someone else the game searched the whole scene for the carrot fields, up to three times, and since 1.0.12 those
  carrots arrive many at once. The fields and the tool used to knock carrots out are now looked up once and kept.
  Works with 1.0.12 players, but everyone should update: the friends are the ones who need it most.

### 1.0.12 (2026-12-08)

- The robot beacon is shared: there is one beacon for everyone and the last one placed wins. Whoever places it, the
  previous one goes away for everyone and the robots head to the new one (before, a friend's beacon stayed next to
  yours and robots ignored it).
- Fixed: with friends digging lots of carrots at once (big tools, robots) the game got slower and slower and friends
  saw the world later and later. Every dug carrot went out as its own network packet and only a few could travel at
  once, so tens of thousands piled up. Events now travel packed together (about 30 carrots per packet), the queue no
  longer gets scanned whole on every reply, and the sending rate no longer gets stuck at its lowest. Everyone needs
  1.0.12: older versions can't join a 1.0.12 host.

### 1.0.11 (2026-12-08)

- Play by IP address, no Steam needed:
  - "Host a game" now asks how: "Host on Steam (invite friends)" or "Host by IP address".
  - Hosting by IP shows the port and this PC's addresses on your network or VPN (Hamachi, Radmin, ZeroTier,
    Tailscale...) for friends to type. Over the internet they type your public IP, and your router must forward the
    UDP port (1234 unless `port` is set in qcmp.ini) to your PC.
  - Friends click "Join by IP address" in the main menu, click the box, type the address (`host` or `host:port`)
    and press Enter (Esc cancels). The last address is remembered for next time.
  - If nobody answers after 10 seconds the panel says so and what to check. When the host stops, friends are told
    and go back to the menu.
- Fixed: a friend reloading the host's world after a reconnect could stay stuck at the main menu, because the menu
  ignored "Continue" when it had only just come back. It presses Continue again after 8 seconds.
- Tests: a new test hosts and joins by IP with real clicks and real typing.

### 1.0.10 (2026-12-08)

Everyone must update: friends on 1.0.9 can't join a 1.0.10 host (protocol 5).

- Fixed: the game could crash for a friend after the host loaded another world (a creature the friend's game
  followed was freed with the old world).
- Fixed: carrots a friend knocked out without picking them up never landed for anyone else (the game needs a tool
  to knock a carrot out, and none was given), so robots couldn't collect them.
- Fixed: carrots the host's collector robots picked up stayed on the ground for friends, who could collect them again.
- Fixed: after a grenade that picks up only some carrots, the others' games either kept the picked ones lying around
  or removed every carrot. Now the picked ones go and the rest lie there for everyone.
- Fixed: after a long freeze a friend could stay stuck "rejoining" in the old world when the game ignored the
  request to go back to the menu; it asks again.
- Fixed: carrot pickups still waiting to be applied could carry over into the next world loaded and remove carrots
  there.
- Fixed: a friend who already held a propeller when you first saw them showed empty hands.
- Fixed: boxes could swap places for a friend joining (they were matched by list order, now by where they are).
- A put-down propeller shows where it actually lands.
- The chat box sits higher, clear of the rest of the UI.
- Tests: the whole suite runs in one go with one host and one client game (`python harness/qc.py suite`), with new
  tests for propellers, collector robots, a big world over a slow, lossy link, slow fields settling, and hatches.

### 1.0.9 (2026-12-07)

- Propellers ("elica") are shared, and the host decides who has each one:
  - Picking one up asks the host. Whoever asks first gets it; everyone else's copy disappears, so the same propeller
    can no longer be picked up by two players.
  - Putting it down shows it again, in the same place, for everyone.
  - Fitting it to a robot asks the host too, and the host fits it only if that robot has none yet. Otherwise the
    carrier keeps the propeller (a chat line says why). Before, a friend could fit a second propeller to a robot that
    already had one, and that propeller was lost.
  - Other players see the propeller in the carrier's hands.
- Fixed: a field could show all its carrots sold but no checkmark. The checkmark needs the field's propeller to be
  collected, and a propeller a friend picked up only counted on the friend's side. It now counts for everyone.
- Fixed: fields that had every carrot dug up but stayed short, often underground. Carrots a grenade blast threw into
  walls or under the floor (before 1.0.6) never came back to be sold. The host already counted a few missing carrots
  as sold after 2 minutes without progress. It now also settles a bigger gap after 5 minutes without progress, so
  existing saves repair themselves while the host plays. The host's log lists unfinished fields every 5 minutes.
### 1.0.8 (2026-12-07)

- Fixed: friends still couldn't lift robots (1.0.2 only handled what happens after the pickup). The game refuses to
  pick up a robot that can't navigate, is asleep or angry, or is busy with a box, and on a friend's side every robot
  the host runs has its navigation switched off and its AI frozen mid-task. Robot.TryCarry now sees such a robot as
  an idle, awake robot on the navmesh for the attempt, and puts everything back if the game still says no. A robot
  someone else is carrying can't be grabbed. `test robotcarry`.

### 1.0.7 (2026-12-07)

- Fixed: joining a big world still hung with 1.0.5: 64 packets in flight, all resent every 250 ms, was still more
  than a Steam relay carried, so Steam's send queue filled up again. Sending now adapts to the link like TCP: the
  window grows while acks come back and shrinks when they don't, the resend timer follows the measured round trip,
  and only the oldest missing packet is resent (the rest are waiting on the other side). Steam's send buffer is
  raised to 8 MB and its send rate cap to 4 MB/s. In a simulation of a slow, lossy relay a 1.5 MB world arrives
  with no refused sends. The host logs the transfer's progress every 3 seconds, and a refused send logs Steam's
  reason.

### 1.0.6 (2026-12-07)

- Fixed: carrots a friend's grenade picked up straight away still landed in everyone else's game, where anyone
  (and any robot) could collect them a second time. The other games replay a blast without the friend's launcher, so
  every carrot it knocked out lay there. Lorenzo's save had 33,000 loose carrots, most likely from this, which is why it grew to 2.7 MB.
  Every pickup of a flying or lying carrot (grenades, tools collecting loose carrots, robots) now removes it for
  everyone. `test blastpickup`. The extra carrots already in a save stay where they are.

### 1.0.5 (2026-12-07)

- Fixed: friends couldn't join a big world (they hung on "Downloading the world" or "Can't reach"). The host sent
  the whole world at once, thousands of packets, and resent them all every 250 ms; past a couple of MB that
  overflowed Steam's send queue, so nothing got through at all, not even the messages that keep players connected.
  Reliable messages are now paced (at most 64 in flight) and the world is sent compressed. Protocol 4: everyone
  needs 1.0.5. A failing send is logged once a second instead of every time (one log had 2.3 million lines).

### 1.0.4 (2026-12-07)

- Fixed: you couldn't see or hear a friend's grenade explosions (grenade launcher, cluster grenades, air strikes).
  Every explosion now plays for everyone. The carrots a grenade knocks out were already shared. `test explosion`.

### 1.0.3 (2026-12-07)

- Fixed: elevators weren't shared. Each player's elevator only went where they had called it, so friends saw it in
  different places and rode different elevators. The host now decides where every elevator goes: a lever, button or
  ride on the platform anywhere is sent to the host, and everyone's elevator heads to the floor the host says. Each
  game still moves its own copy, so riding stays smooth, and a copy that ends up far from the host's is moved to it.
  Two calls at once end the same for everyone (the host's order wins). Opening an elevator hatch opens it for
  everyone. `test elevator`.

### 1.0.2 (2026-12-07)

- Fixed: a field could stay a few carrots short of complete when carrots got lost on the way (for example in a
  friend's robot that only existed on their side). The host now finishes a field whose carrots are all pulled,
  that is at most a handful short and hasn't moved for two minutes. `test fieldsettle`.
- Fixed: carrots a friend knocked out without picking them up (a tool that can't pick up, a full inventory) only lay
  on the ground on their side, so the host's robots never collected them, and they vanished if that friend's
  world was reloaded (one way the field above lost its carrots). They now land for everyone. `test drops`.
- Fixed: only the host could pick up a robot. Anyone can now carry one: while a friend carries it, the host and
  everyone else follow that friend, and the host runs it again from where it was put down. `test robotcarry`.
- Fixed: when the host opened the pause menu, the robots (and everything else the host runs) stopped for everyone.
  With other players in the game the pause menu no longer stops time. `test pause`.

### 1.0.1 (2026-12-07)

- Fixed: robots bought by pressing E weren't shared. The other players didn't see them working and could buy the
  same robot again. The game buys a robot inside Robot.Interact without calling Robot.Purchase, which is all the
  mod listened to; it now watches every robot's purchased flag. `test robots` buys with E now, as players do, and
  checks that a robot can't be bought twice.
- The setup also comes zipped (QCMP-Setup-<version>.zip) for browsers that block .exe downloads.

### 1.0.0 (2026-12-07)

First release.

- Shared world over Steam (lobbies, invites, relay network) or plain UDP: other players as animated figures, the
  shared coin wallet, carrots, fields, gates, chests, keys, tools and upgrades, coin piles, sell points, safes,
  teleport stones, chain stones, carrot boxes, robots and mandragoras.
- Join a game in progress; personal inventories kept per player by the host.
- Reconnecting after a dropped connection, host quitting or crashing, wallet corrections.
- Text chat: Enter to type, lines at the bottom left, join and leave notices.
- Versions: the version shows in the Multiplayer panel, the setup and Windows' Installed apps. Players with a
  different mod version are told which version the host has.
- QCMP-Setup.exe: installs, updates and uninstalls; keeps settings and player data.
