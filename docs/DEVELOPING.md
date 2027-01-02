# Building and testing

Building needs Windows, Python 3.10+, the [.NET 10 SDK](https://dotnet.microsoft.com/download) (on PATH, or
unpacked in `tools/dotnet`; `global.json` keeps a newer one from being used) and Visual Studio or the Build Tools with the "Desktop
development with C++" workload. The tests and some of the checks also need Pillow (`python -m pip install pillow`).
The game is expected in Steam's default folder; set `QC_GAME_DIR` if it's elsewhere.

How it works: `version.dll` (src/proxy, C) is a proxy the game loads from its own folder. It loads `QCMP\qcmp.dll`
(src/qcmp, C# compiled to native code with NativeAOT), which finds the game's classes through the IL2CPP runtime API
and hooks game methods with [MinHook](https://github.com/TsudaKageyu/minhook) (third_party/minhook). The setup
(src/installer) embeds both in `QCMP-mod.zip`, and downloads that file of the newest release, in the repository that the file `REPOSITORY`
names, when that has a higher version. `harness/` drives two copies of the game through a local control port to test it.

1. Build (`python harness/qc.py build`) or take `build/version.dll` and `build/QCMP/qcmp.dll`.
2. `python harness/qc.py deploy` copies them into the game folder (it backs up anything it replaces and
   `python harness/qc.py undeploy` puts everything back). By hand: put `version.dll` next to
   `Quadrillion_Carrots.exe` and `qcmp.dll` + `qcmp.ini` into a `QCMP` folder beside it.
3. `python harness/qc.py build` also makes `build/QCMP-Setup.exe` (src/installer);
   `python harness/qc.py package` makes `build/QCMP-mod.zip` for players. Neither touches a `qcmp.ini` that is there: when the mod starts, it adds the settings
   of `dist/qcmp.ini` that the player's own doesn't have (`OldFiles.Settings`). So a new setting needs its lines there, and no more.
4. Releasing: change `VERSION` (MAJOR.MINOR.PATCH, in a fork a fourth number: see below), add a `CHANGELOG.md` entry, build, test, package, commit and
   tag `v<version>`. Pushing the tag to GitHub builds the setup and the zip there, runs every check that needs no game, and only if
   none fails publishes those very files as a Release with that version's changelog (`.github/workflows/release.yml`; the workflow is
   taken from the commit with the tag, so an older commit has an older one). The mod, the setup and Windows' Installed apps all take the version from that file. Bump
   `Net.ProtocolVersion` whenever the network messages change: a host then turns away other versions and tells them
   which one it has. A fork that changes them needs numbers far from everyone else's (this one counts from 101), or its games and
   the others' take each other for the same version. The first number of `Hello`, all of `Reject` and the lobby's `qcmp`, `proto`
   and `version` are what versions say to each other: they stay as they are.

### What the setup looks for

`REPOSITORY` holds one line, OWNER/NAME on GitHub. The setup asks that repository, and no other, for its latest release. It
takes the version from the tag, which has to be `v` and what is in `VERSION`, and the mod from the file `QCMP-mod.zip`; drafts
and pre-releases don't count. Without a release, without internet or if the answer is of no use, it installs the version it contains.

The game's **Update now** (src/qcmp/Updates.cs) asks the same repository, but fetches `QCMP-Setup.exe`, the whole setup of the newer version.
It puts that into `%LOCALAPPDATA%\QCMP-Update` with a note beside it, `game.txt`: its process id and the game's folder. Explorer starts
the setup, which deletes the note as its answer, waits until the game has closed, installs itself and starts the game through Steam
(`RunFromGame` in src/installer/Program.cs; what it did is in `QCMP\logs\update.log`). The two are always of different versions, so
the folder, the names and the note stay as they are, and a release needs both files, `QCMP-Setup.exe` and `QCMP-mod.zip`.
Both only take a file when it is in a release of that repository, every server on the way is GitHub's, and GitHub's checksum
fits (src/qcmp/Releases.cs). If the repository is renamed or moves, GitHub's answer names the new one and players have to get the next version by hand.

After an update of the game the mod stays off (`Mod.Boot`) and asks whether to look for a newer version; yes starts the setup.
The setup compares the game's `GameAssembly.dll` with the build that the newest version is for, and says so if they don't fit. It
reads that on the release's page, in the line that `qc.made_for()` makes from `names.txt`. Without the line it says nothing.

**In a fork**, put your own repository there, or the setups you give out replace your version with the one they find here. The
setup and its text then say whose mod it is and whose fork; leave the credits and the [licence](../LICENSE) as they are. Give your
versions a fourth number (1.0.2.1 is newer than 1.0.2 and older than 1.0.3), so that they don't pass for versions of the
original. Both go to the same place in the game folder: who runs the setup of the one over the other changes to that, and
keeps settings, mods and saves. The setup sees from `qcmp.dll` which version is there, and offers its own when it's another.

## When the game is updated

Every build of the game calls most of its methods, and some classes, something else. The mod asks for speaking names, and
`src/qcmp/names.txt` says what they are in one build: until that file is made again, the mod stays off and says so. The day it happens:

1. Don't start the game with the mod before step 4 has passed: only then is it known that tests leave your own saves alone.
2. Let Steam finish the update, close the game and run this, with the folder that has your copies of the game's files (see below):

       python harness/names/adapt.py --old "FOLDER WITH THE COPIES"

   It doesn't start the game. It
   - lists the classes of the new build, with a few numbers about the code of every method (`harness/names/classlist`),
   - compares that with the list of the old build and writes `names.txt` for the new one,
   - says what isn't clear, what it found but somebody should look at, and which fields, enums and kinds of things in saves changed,
   - builds the mod and runs `savecheck` (the game's own storage code, in a scratch folder: do the saves stay where they belong?) and
     `initcheck` (does the mod find everything, and does all of it take and return what the mod's code is written for?).

   All it said is in `runs/adapt-BUILD.txt`.
3. Settle what isn't clear. It is in `names.txt` in lines that begin with `#? `: what the method was, and below it the ones it may be now, the
   likeliest first. Take the `#? ` away in front of the right one and delete the others about that method.
   `dotnet run -c Release --project harness/names/disasm -- "<game folder>" Class.method` shows a method's code. If a method takes or returns
   something else now, the mod's code that calls or hooks it has to change too. If a class isn't found, look for it in the new list
   (`dump/classes-BUILD.txt`), take back `names.txt` (git) and run the command again with `--same OLD=NEW`.
   What only other mods may use needn't be settled at once. Nor what only the boss, the elevators, the propellers, the beacon or the page "This evening" need
   (`src/qcmp/Groups.cs`): leave the `#? ` and the mod runs without that part, as the command says at its end (`off  Sync.InitBoss: ...`).
   The Multiplayer menu tells the players, and who has that part can't play with who hasn't.
4. Run the same again. It sees that `names.txt` is for this build and only checks. Go on when it says "Ready for the first start with the mod",
   or that the mod starts without a part, if only names of that part are still not clear.
5. If there are new kinds of things in saves, see that `WorldCheck.cs` lets them in (`harness/guardcheck` with a world of the new version).
6. `python harness/qc.py test` with `presence`, `world` and `tool` first, then `boss`, `bossloot`, `bossjoin`, `expansion` and `objectives`, where most of the
   scrambled names are used, and then the whole suite. A round of `harness/soak.py` finds what no test has thought of.
7. Put the game's build into README.md and CHANGELOG.md, and release.
8. Copy the files of this build for the next time.

**The copies:** the old build is needed for the comparison, and Steam's update overwrites it. So keep `GameAssembly.dll`, `baselib.dll` and
`Quadrillion_Carrots_Data/il2cpp_data/Metadata/global-metadata.dat` of every build that the mod is made for, in a folder of its own with any name, and
all these folders in one: that one is what `--old` takes, and it finds the right build in there by itself. Not in the repository: these are the game's files.
(`adapt.py` also keeps the list of every build it ran with in `dump/`, and takes that one without `--old`. It isn't in Git, though, and a list from
before a change to `classlist` doesn't compare well.)

`python harness/names/adaptcheck.py 5 "FOLDER WITH THE COPIES"` proves `adapt.py` with the one build there is: from two lists of it today's `names.txt` comes out,
and from made-up lists (other scrambled names, methods and classes added, taken out, moved, copied, rewritten or taking something else) the
right names, or "not clear". Run it after a change to `adapt.py`, `match.py` or `classlist`. How much isn't clear after a real update, nobody knows yet.

## Languages

The code has every text in English, inside `Tr("...")` or `Trf($"...")` (src/qcmp/Lang.cs). `src/qcmp/lang/CODE.json` gives
them in another language; what isn't in it stays English. After changing a text, `python harness/langcheck.py` says
which translations are missing, left over or have other values. `python harness/qc.py test lang` goes through all
languages in the game and takes pictures (`runs/lang`). The tests run in English (`QCMP_LANG=en`).
One text is in `version.dll` too, for when `qcmp.dll` can't be loaded: after changing it, `python harness/langcheck.py --write`
writes it to `src/proxy/notice.h`.

## Testing

`python harness/checks.py` builds the mod and the setup and runs every check that needs no game, side by side, in one to two minutes;
`python harness/checks.py langcheck guardcheck` only those and what they need. It shows nothing on the screen. What each one said is in
`runs/checks`. What can't be checked on a PC isn't passed over: the summary says `skipped` and why. GitHub runs the same for every push and
every pull request (`.github/workflows/checks.yml`), without the game and without Steam; the summary is on the page of the run, the
rest in its `checks-output`. A new check that needs no game goes into `JOBS` in harness/checks.py. Each one is described further down.
The workflows name the actions they use by commit, with the version behind it: to update one, change both.

`python harness/qc.py test steam` checks the Multiplayer screen and Steam lobby hosting with one copy (joining
needs a second Steam account, so that part is tested with a friend). `python harness/qc.py test all` launches two copies of the game side by side and checks presence, the
shared wallet, carrot digging, real mouse pulling, join-in-progress, gates/chests/upgrades, the other world objects (`test interactables`),
per-player inventories (rejoin, host quitting) and buying tools/upgrades and taking field keys,
flying carrots (`test flight`), carrot boxes (`test boxes`, `test boxjoin`), robots (`test robots`) and mandragoras (`test creatures`). Logs and screenshots go to `runs/`.
`python harness/qc.py suite` builds, deploys and runs them all in less than an hour. With `--groups 2` two groups of them run side by side
with two games each, which should take about half an hour: the second has its own ports and `runs/group2`, and does without the keys, the mouse and the
settings. A new test that needs one of those goes into `ONLY_ONE` in harness/qc.py. To press a
button or to walk no test needs them: `harness/pad.py` does so by controller, whatever window is in front. Real keys, clicks and typing are left
to `chat`, `menu`, `pausemenu`, `ipjoin`, `door` and, for the tools, `tool`.
A game takes long to start, so the tests take turns with those that run (`SHARED` in harness/qc.py): one list for two players, one for a single big
window, one for three players. A new test goes into one of these, about where its length belongs, as whichever group is free takes the next one. It
starts with `start_pair()`, `_start_host()`, `two_players()`, `one_game()` or `three_games()` (harness/tests.py), which bring the games into the
state of a fresh start: the main menu, the session of any role and port (`as_started`), the options and test knobs. Counters go on, so compare with what
they were before. Only a crash, or something that is read when the game starts, needs `restart_host()` or an own start (`OWN_LAUNCH_TESTS`). Each test gets a
fresh world, except for those in `SAME_WORLD`, which go on in that of the one before. Two groups take
16 GB of free memory and may make Windows enlarge the page file; with less, all runs one after the other. A test that failed runs
once more by itself at the end (not with `--once`, nor if more than five failed). If it gets through then, the summary says `only at the second
attempt`: it isn't counted as passed, and the run has failed. Logs and pictures of the first attempt are in its `first-attempt`.
`python harness/groupcheck.py` checks the groups without the game: run it after a change to
harness/qc.py, groups.py, realsaves.py or screenprefs.py. What a test left out because there was nothing to test it with (`_skip`) stands behind its
result, and the last line of the summary counts those tests. After a run of all tests the summary names the events and streams that no game
got from another (`NEVER CAME`): every game counts them (`{"cmd":"heard"}`) and is asked before it is closed.
A run first looks whether what its tests need is there (`_prepare` in harness/qc.py): the example mods are built, without a setup or with
mods of your own in the game's `QCMP\mods` it stops at once.
`test reconnect` crashes and restarts the host, freezes the client and stops hosting, with the way back through the main menu, as all other
tests of a break have it (`hold` is 0 for them); `test hold` and `test holdthree` cut the line for up to a minute and go on in the same world; `test badnet` hosts on a port that is taken and joins a host
that there isn't; `test safety` checks a bad role and the mod switched off; `test parts` plays without the boss and the elevators
(`QCMP_SPOIL=Class.name=other,...` has the mod look for another method or field, as if an update had changed the game); `test install` deploys and undeploys into a scratch folder and checks the zip; `test setup` installs, updates and
uninstalls with QCMP-Setup.exe in a scratch folder, `test setupover` does so over other versions of the mod and with releases that are of no use.
`test setupgame` has the setup started as by the game's **Update now**, and `test update` presses that in the game, with a friend connected.
`dotnet run -c Release --project harness/updatecheck` checks without the game what it makes of every kind of answer, file and redirect. None of them asks GitHub.
`python harness/setupshot.py FOLDER` drives the setup's window (install, repair, update, a damaged download, another build of the game) on a hidden
desktop and photographs it. `python harness/film.py movie out.webp 4 walk run wave hug` draws the players' animations
without the game, with the code and the meshes that the mod uses; harness/avatarcheck checks them.
`harness\hookcheck\check.cmd <dotnet.exe>` checks the hooks of `build\version.dll` without the game: every kind of argument, and
errors of the game (C++ exceptions) that must get through hooks written in C#. With the game's folder as second argument it
also hooks a method of the game's own code. Run it after any change to `src/proxy`.
`python harness/noticecheck.py [folder for the pictures]` checks the message that the mod didn't start, without the game and on a
hidden desktop: every way to fail, every language, and that it never comes with `save_dir` set or `role = off`, as nobody would
click it away in a test. Run it after any change to how the mod starts (`src/proxy`, `Init` to `StandAside` in `Mod.cs`).
`test chat` sends chat both ways, types into the real game window (typing doesn't move the player, Esc doesn't
open the pause menu), checks the join/leave lines and the version handshake, and that an older mod is turned away.
`test tweaks` checks that the host's gameplay options reach the client, that coins are multiplied once, and that nothing
changes while they're off.
`test pings` checks the marks that players point with: the place, the colour, how long they stay, and what other PCs could send.
`test emotes` checks emotes, interactions and giving carrots, also when a connection drops halfway; `test emotepad` the wheel with
a controller.
`test pad` has both players turn, walk, jump, dig and open the pause menu by controller at the same time, with no game in front.
The mod gives each test game a controller of its own for that (`{"cmd":"pad"}`, `Pad.cs`; `harness/pad.py` walks and aims with it).
`python harness/padplay.py MINUTES SEED` has three players play by controller only and compares their worlds after every round, as
`harness/soak.py` does for players who do far more, but by commands.
`dotnet run -c Release --project harness/emotecheck` checks their messages and thousands of cut-off gifts without the game,
the emotes that mods bring, where a mark is on the screen and which of them count (`PingMark.cs`), the pictures that the mod draws itself and that no name on
the map covers another one (`Pictures.cs`; with `UI_PICTURES=FOLDER` the pictures are written there), that files of older versions (`OldFiles.cs`) keep everyone's inventory and settings, the copies of the
host's world (`WorldCopies.cs`): which ones stay, and saves, full disks and crashes in the middle of one; that one is taken back
(`Restore.cs`) whole or not at all, whichever step fails, also if the power goes and the copies are on another drive (`QC_WORLDS=FOLDER` does it with the real worlds in there too); which friends' worlds can be
gone on with (`FriendWorlds.cs`); and that nothing personal is
left in the logs that players pack for others (`LogPack.cs`). A name or typed address that gets into the log goes through
`Log.Private` first, or it can't be taken out. `test copies` puts a copy of the world back by hand, `test restore` with the button. `test modemotes` plays
mods' emotes with two players: the wheel's pages, sounds, messages between mods.
`dotnet run -c Release --project harness/contestcheck` plays harvest contests between up to 17 players without the game: late numbers, clocks
that differ, players who leave, come back or can't be heard for a while, a host that stops, and numbers that can't be. `test contest` has
the page that starts one and the ranking on the screen. `{"cmd":"contest_add","count":5}` adds to what the
player harvested without digging, and `contest_start` takes any number of `seconds`.
`test avatar` checks the other player's figure (walk, crouch, jump, pulling, held tools) and saves screenshots of each pose.
`test map` opens the game's map by controller and checks the friends' marks on it: the place, the colour, the name, and that none is left over.
`test worlds` has the host change worlds under a friend and a friend start one of their own while waiting, `test handover`
has players leave with a robot and a box in their hands, and `test alone` goes on without the host. In `test friendhosts` a friend does that and then hosts the world. In
`test carryon` the host allowed it, its game is killed, and the world goes round: to a friend, and back to the host's own save. `test carrotcheck` makes one
game forget some carrots and measures how long that lasts.
`dotnet run -c Release --project harness/tallycheck` checks the page "This evening" without the game (`TallyBook.cs`): adding up, also for who
comes back, titles, broken messages, and how 17 players fit in every language. `test tally` has both players pull out, blow up and sell known
numbers, compares both pages, and takes pictures of them (`runs/tally`).
`test drawn` takes pictures of this page and the one with the copies at 1280 x 800, 21:9 and 16:9 (`runs/drawn`), and goes through the list of
copies by controller. `panel_plain` in the state says whether `MenuDrawn.cs` gave up: then pages are text and buttons only.
`harness\modcheck\check.cmd <dotnet.exe>` checks the mod loader without the game.
`python harness/forgetcheck.py` looks for everything that `Sync` keeps from one frame to the next. What is forgotten when another world is
loaded, a session starts or ends, or a join begins is one table, `Forget.cs`. A new list goes into a `Forget...` method of its file that is
in there, or says at its declaration why it is kept (`// kept: ...`). Whether it is the right moment, the check can't tell.
It also finds what only a part of the mod looks up that may be missing (`Groups.cs`), when another file uses it.
`dotnet run -c Release --project harness/linkcheck` checks the connection without the game: events over a network that loses and
reorders packets, how late they are, who knows whom after joining, that the poses of boxes, robots and creatures come out as they
went in, what a host's frame costs with many friends, and that the carrot check puts right what is wrong and nothing else.
`dotnet run -c Release --project harness/lobbycheck` checks who is in which Steam lobby (`Lobby.cs`) with a made-up Steam that drops out,
answers late, never or with an error, and comes back: the host makes one lobby anew and not two, the friends come along, nobody is left in one
that isn't wanted any more, and no game that runs is ended by it. What the real Steam does with one account is in `test steam`.
`dotnet run -c Release --project harness/guardcheck [World.bin ...]` checks what the mod lets through from other PCs, without the
game. All events and streams stand in one table, `Messages.cs`: who may say it, whether the host passes it on, what happens to it while
the world is loading, what is done if two players do it at once, which file applies it, and what it is made of. A new one needs its number
and its line there, or everyone refuses it, and a case in that file; the check goes through the table. `WorldCheck.cs` looks
through the host's world before the game loads it; if a game update adds a new kind of class to the save, it has to be allowed there.
`eyes-wave`, `eyes-pull` or `eyes-carry` draws a clip as the player sees their own arms (`AvatarView.cs`); `eyes-tool1` and
`eyes-use1` need the game's tools, which are not in this repository (`QCMP_FILM_TOOLS`, read in `Film.cs`).
