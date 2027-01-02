<p align="center"><img src="assets/logo.png" alt="" width="128"></p>

<h1 align="center">Quadrillion Carrots Together</h1>

**Play [Quadrillion Carrots](https://store.steampowered.com/app/5152560/) with your friends: an online co-op
multiplayer mod, with characters and a mod loader.** One world, one wallet, up to 17 farm animals pulling carrots
together, through Steam or by IP address. It also adds emotes and difficulty settings.

![Eight players in one world: cats, rabbits, wolves and lynxes, each with its own look and a tool in hand](docs/images/characters.jpg)

> **Support the people who made the game first.** Quadrillion Carrots was made by
> [TryMyGames](https://store.steampowered.com/curator/46875251) and published by
> [Own It Interactive](https://store.steampowered.com/curator/46583127). Making that game took far more work than this
> mod did, and deserves far more support. If you like playing it with friends, buy it, review it, tell people about it,
> and get your friends their own copies.

> **This mod was made with AI.** Its code, its 3D characters and its texts were written by an AI (Claude), directed and
> tried out by a person, on top of [XEDGit's multiplayer mod](https://github.com/XEDGit/Quadrillion-Carrots-MP-mod).

This is an **unofficial fan mod**, not affiliated with the game's makers. It contains none of the game's files, changes none
of them, and removing it puts everything back.

## What it adds

| | |
|---|---|
| **Multiplayer** | Join a friend's world through Steam, even in the middle of a game, or by IP address. Coins, carrots, gates, tools, robots, mandragoras and the island's boss are the same for everyone ([the whole list](#what-is-shared)) |
| **Characters** | Cat, rabbit, wolf or lynx, male or female, with hair, clothes, coats, colours and accessories to choose from |
| **Your own body** | You see your own paws on the tools and your clothes when you look down, alone too |
| **Emotes and interactions** | A wheel to wave, dance, clap, laugh, sit, look sad or give a thumbs up; with a friend, high fives, hugs, pats and giving carrots. Mods add more |
| **The boss, together** | The island's boss goes for every player, and each player after the first multiplies its health by 1.5 |
| **This evening** | A page with what each of you pulled out, collected, sold and blew up in this session, and a title for whoever leads in something |
| **Difficulty** | Easy, Normal and Hard, or your own mix of six settings |
| **Mods** | A loader with its own tab: put zips in a folder, turn them on and off. Pictures, models and sounds can be replaced without programming |
| **13 languages** | The mod speaks the language chosen in the game's Settings, every one the game has. The translations were made with AI too: corrections are welcome in [src/qcmp/lang](src/qcmp/lang) |
| **Chat** and names above the players | Each can be turned off |
| **Friends on the map** | The game's own map shows where your friends are and where they look, in their colour and with their name |

![The boss of the island, with another player in front of it](docs/images/boss.jpg)

![The emote wheel](docs/images/wheel.jpg)

![A hug, a high five and a pat](docs/images/interactions.jpg)

Everything is in the game itself: a **Multiplayer** button in the main menu and the pause menu opens a screen that works
like the game's own Settings.

| | |
|---|---|
| ![The button in the main menu](docs/images/menu.jpg) | ![The Character tab](docs/images/tab-character.jpg) |
| ![The Difficulty tab](docs/images/tab-difficulty.jpg) | ![The Mods tab](docs/images/tab-mods.jpg) |

## The characters

![The eight characters](docs/images/portraits.jpg)

| Character | Hairstyles | Outfits | Coats | Accessories | Which accessories |
|---|:-:|:-:|:-:|:-:|---|
| Cat (male) | 4 | 3 | 4 | 6 | Straw hat, flat cap, knitted hat, round glasses, bell collar, sleepy mouse |
| Cat (female) | 4 | 3 | 4 | 6 | Headscarf, straw hat, daisy crown, round glasses, bell collar, sleepy mouse |
| Rabbit (male) | 4 | 3 | 4 | 5 | Flat cap, straw hat, round glasses, carrot for later, clover wreath |
| Rabbit (female) | 4 | 3 | 4 | 5 | Daisy crown, headscarf, round glasses, carrot for later, clover wreath |
| Wolf (male) | 4 | 3 | 4 | 5 | Knitted hat, flat cap, round glasses, sheep's clothing, moon pendant |
| Wolf (female) | 4 | 3 | 4 | 5 | Straw hat, knitted hat, daisy crown, sheep's clothing, moon pendant |
| Lynx (male) | 4 | 3 | 4 | 5 | Knitted hat, flat cap, round glasses, feather band, binoculars |
| Lynx (female) | 4 | 3 | 4 | 5 | Knitted hat, headscarf, daisy crown, feather band, binoculars |
| **All together** | **32** | **24** | **16** | **42** | 14 different ones |

Hair and accessories can also be left off. Everyone chooses the colours too: 12 for the hair, 9 for the coat, 13 for the
clothes, 13 for their trimmings and 7 for the eyes. That makes more than 380 million different looks, and
**Surprise me** picks one of them.

![The same characters, dressed differently](docs/images/dressed.jpg)

Choose yours on the **Character** tab. The figure beside it shows the result, and the others see it at once, also in the
middle of a game.

## Install

You need Windows and your own copy of the game on Steam. This version is for game build 27552034 (20 December 2026);
after a game update that it doesn't know, the mod says so, stays off, and asks whether to look for a newer version.

1. Download `QCMP-Setup.exe` from the [latest release](../../releases/latest).
2. Run it and press **Install**. It finds the game through Steam, and **Change** picks another folder. Windows may warn
   about an unknown publisher, as the setup isn't signed: More info > Run anyway. The setup starts in the language of
   your PC; the button at the bottom right picks another of the 13.
3. Start the game through Steam as usual, and press **Multiplayer** in the main menu.

![The setup](docs/images/setup.jpg)

**Updates:** press **Update now** in the game, the last line of the **Multiplayer** screen. It downloads the newest version from
here; then the game closes, the update is installed, and the game starts again through Steam. Your world is saved first, and if
friends are playing in it, you're asked before their game ends. Your settings are kept. Everyone who plays together needs the same version.

When you open the Multiplayer screen, the mod asks GitHub once per start of the game whether there is a newer version. GitHub then sees
your IP address and the version you have, as with any web page. Turn that off under **Options** (or `update_check = 0`): then the
line says **Look for updates** and asks when you press it. Nothing is downloaded before you press **Update now**, and only what
GitHub lists, with its checksum, is installed.

Or run the setup again: it shows the newest version beside the one you have and installs it. It also repairs the mod
and uninstalls it, which Windows' Installed apps can do too.

Playing together through Steam has been tried out with a friend, and works. If something goes wrong for you, please open an
issue.

By hand: unzip `QCMP-mod.zip` into the game folder (Steam: right-click the game > Manage > Browse local files), so that
`version.dll` sits next to `Quadrillion_Carrots.exe` with the `QCMP` folder beside it. To uninstall, delete those two;
first move the [copies of your world](#copies-of-your-world) out of `QCMP\world-copies`, and
[friends' worlds you went on with](#when-the-host-is-gone) out of `QCMP\friends-worlds`, if you want to keep them.

## Play

### With Steam friends (default)

Start the game through Steam as usual. The main menu and the pause menu (Esc) have a **Multiplayer** button. Its screen
works like the game's Settings: Q and E change the tab, Esc goes back.

- **Host:** press **Host a game** (from the main menu or while playing), then **Host on Steam (invite friends)**
  and **Invite friends** to open
  Steam's invite window. Your friends join the world you're in, even mid-game. **Stop hosting** ends it.
- **Join:** accept the Steam invite (it works even if the game is closed), use "Join game" on the host in your
  Steam friends list, or press **Join \<name\>** on the screen for a friend who's hosting. If you're playing your
  own world, the screen takes you back to the main menu first (the game saves as usual).
- Everything goes through Steam's relay network: no port forwarding, and nobody sees anyone's IP address.
- **Chat:** press **Enter**, type, **Enter** sends (**Esc** cancels). Lines show at the bottom left for a few
  seconds, along with who joined or left. While the line is open the game ignores the keyboard and mouse.
- **Emotes:** press **B** for the emote wheel, point and click (or hold **B**, point and let go): wave, thumbs up, clap,
  laugh, dance, sit or sad. With another player in front of you, also high five, pat, hug (they press **B** to agree to a
  high five or hug) and give them up to 10 of your carrots. What they have no room for stays with you. Change the key in
  the game's Settings, at the bottom of the Controls tab. With emotes from mods the wheel gets more pages: turn them with
  the mouse wheel. **Try an emote** on the Character tab shows each one on your animal.
  With a controller: **up on the D-pad** opens the wheel and agrees to a high five or hug. Point with a stick, **A** chooses,
  **B** closes, **LB** and **RB** turn the pages. Or hold up, point with the right stick and let go. `emote_button` in
  `qcmp.ini` sets another button.
- **Pointing:** press the **middle mouse button**, and everyone sees a mark in your colour where you look (up to 500 m away), with your
  name and the distance: for 8 seconds, through walls, and on the map. Point again and it moves. Change the key in the game's Settings,
  at the bottom of the Controls tab. With a controller, **Point here** is on the emote wheel; if you turned emotes off, the wheel's
  button points right away.
- **Versions:** everyone needs the same mod version (on the Play tab). Joining a host with another version
  says which version the host has and where to get the newest, or press **Update now** there. This fork and the
  original mod don't play together, whatever their versions.
- While you play in a friend's world, saves go to `QCMP\client-save`; your own save is untouched and comes back
  when you return to the main menu. Going to the main menu, or **Leave**, takes you out of their game; join again to come back.

### By IP address (LAN, VPN, port forwarding)

- **Host:** press **Host a game**, then **Host by IP address**. The screen shows the UDP port (1234, `port` in
  `qcmp.ini`) and this PC's addresses on your network or VPN (Radmin, Hamachi, ZeroTier, Tailscale...).
- **Join:** in the main menu press **Join by IP address**, click the box, type the host's address (`host` or
  `host:port`) and press **Enter**. The last address is remembered.
- Over the internet friends type the host's public IP, and the host's router must forward that UDP port to the
  host's PC. Windows may ask to let the game through the firewall the first time.
- **Password:** without one, whoever has your address and the mod can come in. **Set a password** is under **Host a game**
  and on the screen while you host; friends are asked for it when they join. It is kept in `qcmp.ini` (`password`) and
  never sent over the network itself, but what you play isn't encrypted.

**Removing a player** works on Steam too: while you host, press **Remove a player** on the Multiplayer screen, then the
player. They can't come back until you press **Let removed players back in** or host anew. By IP address that goes for
everyone at theirs who isn't in the game already.

The same works from settings alone, without the screen:

- **Host:** set `role = host` in `QCMP\qcmp.ini`, start the game, Continue or start a New Game.
  `password = <...>` asks friends for one.
- **Friends:** set `role = client` and `host = <host's IP>` (and the host's `password`), start the game and wait on the main menu: the
  host's world downloads and loads by itself (`join = 1`). It works while the host is already playing.
  Going back to the main menu loads it again; close the game to stop.
  The client copy of the world lives in `QCMP\client-save`, so a friend's own save is never touched.
- Over the internet the host forwards UDP port 1234 (or uses a VPN such as Tailscale/ZeroTier).
- `role = off` (or the `QCMP_DISABLE` environment variable) turns the mod off.

## Options

The Multiplayer screen has them on two tabs, **Difficulty** and **Options**. Everything is saved in `QCMP\qcmp.ini`,
where you can also type values in between (with a point: `1.5`).

**Difficulty** sets the six gameplay options at once; change one yourself and it says Custom:

| | Coins earned | Prices | Tool damage | Mandragora toughness | Player speed | Robot speed |
| --- | --- | --- | --- | --- | --- | --- |
| Easy | x1.5 | x0.75 | x1.5 | x0.75 | x1.25 | x1.25 |
| Normal (the game as it is) | x1 | x1 | x1 | x1 | x1 | x1 |
| Hard | x0.75 | x1.5 | x0.75 | x1.5 | x1 | x0.75 |

| Setting in `qcmp.ini` | Values | Default | What it does |
| --- | --- | --- | --- |
| `tweaks` | 0 or 1 | 0 | Turns the gameplay options below on. At 0 the game plays as usual |
| `coin_multiplier` | 0.1 to 10 | 1 | Coins earned |
| `price_multiplier` | 0.1 to 10 | 1 | Prices of upgrades paid in coins, robots and sell points (not tools) |
| `tool_damage` | 0.1 to 10 | 1 | Damage dealt by tools |
| `creature_toughness` | 0.1 to 10 | 1 | 2 = mandragoras take twice as many hits |
| `player_speed` | 0.5 to 3 | 1 | Walking and sprinting |
| `robot_speed` | 0.5 to 3 | 1 | How fast robots travel |
| `max_players` | 2 to 17 | 17 | Players in a game you host, you included. On Steam a higher number counts from the next time you host |
| `boss_players` | 1 to 17 | 17 | From how many players on [the boss's health](#the-boss) stops growing in a game you host. 1 = it never grows, 17 = no limit |
| `name_tags` | 0 or 1 | 1 | Names above the other players |
| `chat` | 0 or 1 | 1 | In-game chat |
| `emotes` | 0 or 1 | 1 | Emotes and interactions. At 0 there is no wheel, and nobody can pat or hug you or give you carrots |
| `own_body` | 0 or 1 | 1 | Your own animal in first person: its paws on the tools, its body when you look down |
| `update_check` | 0 or 1 | 1 | Ask GitHub for a newer version when you open the Multiplayer screen, once per start |
| `friends_may_host` | 0 or 1 | 0 | In a game you host: friends may [go on hosting your world](#when-the-host-is-gone) when your game stops or crashes |

- In multiplayer the **host's** gameplay options count for everyone. Friends see them in their screen but can't change
  them, and get their own back when they leave. The last eight settings are each player's own.
- **The coins are real:** what you earn, save or lose through the multipliers goes into the host's saved world and stays
  there, also after you turn the options off. Copy your save first if that matters to you.
- An option a game update broke shows "not available" and does nothing; the log says why.

## Mods

Put zips in `QCMP\mods` (the **Mods** tab opens the folder) and turn them on in the main menu. Everyone in a game needs the
same mods as the host: whoever has others is told which ones are missing, turned off, extra or different. Mods are never
downloaded or sent to anyone. **Only turn on mods you trust**: one with code can do anything on your PC. BepInEx and
MelonLoader mods don't work.

**Want to make one?** Pictures, models, sounds and emotes take no code; with code a mod can do anything, and talk to
itself in your friends' games. [docs/MODS.md](docs/MODS.md) explains it all, from a first mod in five minutes to hooking the
game's own methods, and how to have yours listed here.

## What is shared

Everyone in the game shares:

- Other players as animated figures: walk, sprint, crouch, jump, look up/down, pull and dig, holding a copy of their selected tool, which you hear and see at work
- Coin wallet
- Carrots pulled / dug (by tool or explosion), and the carrots flying out of a dig and lying on the ground
- Grenades from the launcher: everyone sees them fly and go off
- Boomerangs in the air, and the plane and the bombs of an air strike
- Field sold and pulled progress
- Gates (whoever has the key opens it for everyone)
- Chests, field key pillars, loose keys
- Tools and upgrades (bought once from the shared wallet, everyone gets them)
- Joining a running game
- Coin piles, bought sell points, opened safes
- Ancient stones / teleports and rabbit holes
- Chain stones: energy balls fly into the great gate, which opens for everyone
- The objectives at the top of the screen: a key anyone takes, a gate anyone opens and carrots anyone picks count for everyone
- Collectables, tools lying around, unlocked zones and the giant carrot with its coins
- Doors (synced, but untested: no doors found in the current world)
- Personal inventories: each player has their own, kept with the host's world (below)
- Carrot boxes: spawning, carrying (the carrier moves it for everyone), selling (only by whoever holds it)
- Robots: bought once for everyone; the host runs them and everyone sees them work
- Mandragoras: the host runs them around every player; anyone can hit, kill and catch one, the catcher keeps it
- Falling rafts, targets and exploding carrots. Balloon bridges too, but untested: no bridge found in the current world
- The boss of the island (below)

### The boss

The host runs it and everyone sees the same fight. It goes for each player in its arena in turn, and stays in the fight as
long as one of them is there. Its health depends on how many players are in the world: each one after the first multiplies
it by 1.5. The host can end that at any number of players: **Options**, Players the boss counts (`boss_players`).

| Players | 1 | 2 | 3 | 4 | 5 |
| --- | :-: | :-: | :-: | :-: | :-: |
| Health | x1 | x1.5 | x2.25 | x3.38 | x5.06 |

The carrots knocked out of it are for everyone: all see the same ones, whoever hit, and each can be picked up once. If two
players grab one at the same moment, the host's game decides who keeps it. The boss's reward is there for everyone.

## Your own inventory

The coin wallet is shared, but carrots, keys, mandragoras and ultimate points belong to each player. The host
keeps every friend's inventory in its own save folder (`Game\qcmp-players-<run>.json`, next to `World.bin`), so
when you rejoin that world you get your own stuff back, not a copy of the host's. A player new to the world starts
with an empty inventory. Your copy is also kept on your PC (`qcmp-inventory` in the `QCMP` folder, or in
`QCMP\client-save` when you join by IP), so if the host
quits or crashes before saving your latest pickups, you get them back the next time you join (the newer copy wins).
The bonus of a fountain is for whoever uses it. The lever that replants lost carrots is for the host: it leaves alone what
everyone has, also who isn't there, and the others go back to the main menu for a moment and load the changed world.
You are recognised by `qcmp-player-id.txt` next to it; keep that file if you move to another PC.

If someone doesn't come back, the host can have their things: in the world, open the Multiplayer screen, choose **Take over
an absent player's things** and then the player. Should they return after all, they start with an empty inventory.

## When the host is gone

A friend can go on hosting your world when you stop or your game crashes, and you can take it back later. Allow it first, while you
host: **Options**, **Friends may go on hosting** (`friends_may_host`). It is off unless you turn it on, and counts for everyone in
your game. Their games are then told every few seconds what each player has in this world.

- **Going on:** in the world of a host who is gone, a friend opens the Multiplayer screen from the pause menu and presses **Go on
  hosting this world**. After a crash the button can take 15 seconds to appear (`timeout` in `qcmp.ini`): before that it could just
  be a short break in the connection. The others join them as they would any host, and everyone has what they had. Whoever went
  back to the main menu finds the world there under **Go on with a friend's world**, until they join somebody else.
- **Where it is:** the friend's own save stays as it is. Your world gets a folder of its own in `QCMP\friends-worlds`, named after the
  date and time, and stays there, also when they join other games. To continue it another day: main menu, Multiplayer, **Go on
  with a friend's world**, then host it. The mod never deletes these folders; you can, while the game is closed.
- **Taking it back:** join your friend. When they stop hosting, press **Go on hosting this world** in turn. The game sees that it is
  your own world, and shows how long your save and this one were played and when yours was saved. If you choose this one, your save is
  first copied to `QCMP\world-copies\replaced`, where the mod never deletes it, then replaced. Nothing is replaced without that question, or if the copy can't be made.
- Both can go on separately, too: two worlds then, and only one of them can be your save.
- After a crash, what the host picked up in the last seconds can be missing.

## Copies of your world

What friends do in your world goes into your save. So when you host, the mod first copies your world, as it was last saved, to
`QCMP\world-copies` in the game folder: a folder named after the date and time, with `World.bin` and, if friends were there
before, the `qcmp-players-<run>.json` that belongs to it. The last ten copies stay, and the first of each day for a week. Rename
a folder and the mod never deletes it. If a copy can't be made, you can host all the same, and the game tells you.
Setup's uninstall leaves the copies where they are.

To take one back, press Multiplayer in the main menu and choose **Copies of your world**. It is there once there is a copy, and as
long as you neither host nor have joined. The list has the newest first, with when it was made and how long the world was played.
Choose one: beside the list you see it next to the world you have now, and only **Take this copy back** does it. Then press Continue.

- The world you have now is copied to `QCMP\world-copies\replaced` first, with everything your friends have in it. It is on the
  same list, so you can take it back the same way. The mod never deletes the copies in there.
- If that goes wrong, your world is put back as it was, and the page says so. Should even that fail, it says in which folder your
  world is.
- Your friends normally keep what they have collected since, as what is on their own PC is newer than the copy.
- A copy that is damaged, or that a newer version of the game made, isn't on the list, nor is one whose folder you renamed.

By hand, for instance for such a folder, or if the game doesn't start:

1. Close the game.
2. Open `%USERPROFILE%\AppData\LocalLow\OWN IT SOLUTIONS\Quadrillion Carrots\Game` and copy what is in there somewhere else, in
   case you want it again.
3. Delete the `qcmp-players-....json` files there, and copy everything from the copy's folder over it, so that it replaces
   `World.bin`.
4. Start the game and press Continue. If Steam asks which files to use, choose the ones on this PC.

The game itself keeps the three states before the last save, in `Quadrillion Carrots.recovery` beside `Quadrillion Carrots`. They
are often only minutes old. Leave them alone: the game takes the newest of them by itself when `World.bin` is missing or broken,
so replace that file, don't just delete it. Friends' own PCs remember what they have: what they picked up since then they keep.

## When something goes wrong

- **Lost connection:** the game keeps running for everyone. If the connection is back within two minutes, everyone simply
  plays on in the same world, and what each side did meanwhile then arrives at the other. If two did the same, like
  buying a tool, it counts once, and the second gets their money back. Only blows at a boss or a creature don't count. After 15 seconds (`timeout` in `qcmp.ini`) the others
  are told, the friend's figure disappears, and the host lets go of what the friend was carrying.
- **After longer than two minutes** (`hold` in `qcmp.ini`, in seconds; 0 turns the above off) the friend still reconnects by itself as
  soon as the host answers, but goes back to the main menu for a moment and loads the host's world again. Whatever the
  friend did while cut off is undone then. The same happens if the host loaded another world or restarted the game
  meanwhile, or if the friend's internet address changed. In a full game, the place of a friend who is cut off goes to whoever joins.
- **The host quits or crashes:** with Steam, friends are told the host stopped hosting and can keep playing that
  world on their own until they go back to the main menu (then their own save comes back), or
  [go on hosting it](#when-the-host-is-gone) if the host allowed that. Over UDP, friends wait
  for the host to come back and then rejoin by themselves. After a crash the world is as it was last saved. You keep
  what you picked up since then, and what you used up since then is yours again: a key whose gate is closed again, or
  carrots you had sold.
- **Coins:** the host's wallet is the reference; small differences (rounding with huge amounts, a lost message)
  are corrected within a couple of seconds.
- **Settings mistakes** (unknown role, a UDP port that's taken, a host name that doesn't exist) never stop the
  game: it runs as single player and the Multiplayer screen says what's wrong.
- Logs are in `QCMP\logs` (the last 30 starts). To send them to somebody, press **Pack the logs for sending** under
  **Options**: it puts a zip on your desktop (on a Steam Deck: in the `QCMP` folder). Names, IP addresses, Steam numbers, the
  Windows user name and the chat aren't in it.

## Under the hood

The files and folders of the mod are called QCMP, the short name it has had from the start.

`version.dll` is loaded by the game and loads `QCMP\qcmp.dll`, C# compiled to native code, which hooks the game's own
methods. [docs/DEVELOPING.md](docs/DEVELOPING.md) says how to build and test it, [NOTES.md](NOTES.md) how the game and the
mod work inside, and [CHANGELOG.md](CHANGELOG.md) what changed in every version.

## Thanks

- **TryMyGames**, for the game.
- **[XEDGit](https://github.com/XEDGit)** (Lorenzo), whose
  [multiplayer mod](https://github.com/XEDGit/Quadrillion-Carrots-MP-mod) this one is built on, and everyone who worked on
  it.
- **[Rovart](https://github.com/Rovart)**, whose fix made it work with the current build of the game.
- [MinHook](https://github.com/TsudaKageyu/minhook) by Tsuda Kageyu, and [.NET](https://github.com/dotnet/runtime).

## Licence

[MIT](LICENSE): do what you like with it, but keep the copyright notices. MinHook, in `third_party/minhook`, is under its own
BSD 2-Clause licence. The game, its name and its pictures belong to their owners.

## You need the game

This mod does nothing on its own. **You have to buy Quadrillion Carrots to use it**, and so does everyone you play with:

**[Quadrillion Carrots on Steam](https://store.steampowered.com/app/5152560/)**

It is the best way to support the people who made it.
