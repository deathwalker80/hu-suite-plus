# HU Suite Plus

One Windows program (a single `.exe`, nothing to install) for people who work on more than one car: it reads what
head unit is connected with the ENET cable and opens the right program for it. It brings together DeathWalkeR's single
apps, which stay available on their own for those who work only on their own car.

**Status: 0.5.7, not tested in a car yet.** The detection was checked against MGU Plus's own parser (420 SVK answers,
same result case by case) and against a simulated HSFZ gateway. MGU Plus 2.0.0 (C#) was checked against MGU Plus
1.4.1 (Python) byte for byte and against a simulated MGU, see its repository.

## Modules

| Module | Head units | In 0.5.7 | Source |
|---|---|---|---|
| NBT Companion | NBT EVO (ID4 / ID5 / ID6) - BMW, MINI, Toyota Supra | 1.3.8 | [deathwalker80/nbt-companion](https://github.com/deathwalker80/nbt-companion) |
| NBT Companion Classic | Original NBT (2013-2016) - BMW, MINI | 1.1.10 | [deathwalker80/nbt-companion-classic](https://github.com/deathwalker80/nbt-companion-classic) |
| Entry Plus | EntryNav2 / Entry Evo - BMW, MINI | 1.0.7 | [deathwalker80/entry-plus](https://github.com/deathwalker80/entry-plus) |
| MGU Plus | MGU iDrive 7 / iDrive 8 - BMW, MINI, Toyota | 2.3.5 | [deathwalker80/mgu-plus](https://github.com/deathwalker80/mgu-plus) |
| Car Image Plus (extra) | Picture of the car on NBT EVO (ID6) - BMW, MINI. Not tried in a car yet | 0.1.1 | [deathwalker80/car-image-plus](https://github.com/deathwalker80/car-image-plus) |

The modules are **not copies**: the suite repository holds the single apps as git submodules (`modules/`) at a fixed
commit, and compiles their sources as they are. Only two files of each app are left out: `Program.cs` (the suite has its
own) and `Core/SelfUpdate.cs`, replaced at build time by `src/Modules/<Module>/Hosted/SelfUpdate.cs` (same API, no
self-update: inside the suite the running exe is `HU-Suite-Plus.exe`, and the suite updates itself, modules included).
Car Image Plus has no self-update; its program for the head unit (`carimage-tool`, ARM QNX) comes ready built from its
repository (`tool/out/`), and the tests check that it is the build tested there. It is an extra for units that NBT
Companion works on: the detection never proposes it.
MGU Plus leaves the scale of its window to Windows, a mode a process takes once at its start: the suite closes and opens
it in a new instance of itself (`--module mgu`).
Moving a module to a newer version is moving its submodule to the new commit. Each module keeps its own version, its
own settings, logs and backups (the same folders as the single app), so a car's data is the same in both.

## How it recognises the car

Read only, every 4 seconds while the home page is open:

1. a network adapter with a `169.254.x.x` address (ENET cable plugged in);
2. the HSFZ vehicle announcement, UDP 6811: the gateway answers with the VIN;
3. once per car, the head unit's SVK: `22 F1 01` (ReadDataByIdentifier) to the head unit `0x63` through the gateway,
   HSFZ TCP 6801. It is the only request the suite sends to the car: no session change, no security access, no routine,
   no writing.

The SVK is parsed exactly as MGU Plus does (`mgu7/diag.py`, ported 1:1 and checked case by case). The table holds only
rules taken from code that already works on cars:

| SVK | Result |
|---|---|
| BTLD `00003F36`, or MGU Plus's MGU rule (`detect_variant`) | MGU iDrive 7 / 8 (proposed: MGU Plus) |
| exactly one BTLD `00001275` or `00001FFD` (MGU Plus's `is_nbt`) | NBT family: the SVK does not tell the original NBT from the NBT EVO, the user chooses |
| anything else | not in the table: the user chooses |

Nothing is guessed: when the table has no answer, every module can be opened by hand, and the choice is remembered on
that PC for the same hardware + bootloader (only as a proposal: modules are always opened by the user). Each reading is
saved in `Documents\HU-Suite-Plus\units\` (VIN, gateway, raw SVK, records): these files are what grows the table with
real units.

## Opening a module

The module's own window replaces the home page and works exactly as the single app (its pages, its automatic
connection, its log). While a module is open the suite holds the single app's mutex: the single app refuses to start,
and the suite refuses to open a module whose single app is already running, so two programs never work on the same
head unit together. When the module is closed the suite asks whether to go back to the home page (a new, clean instance
of the suite: nothing of the module keeps running in the background) or to exit.

## Remote session (beta, read only)

For a car that is not at your PC. The person at the car runs **HU Suite Remote Agent** (a small separate program, not
this suite) with the ENET cable plugged into the car and into their PC; the two programs meet over
[Tailscale](https://tailscale.com).

- In this phase the suite can only **read** remotely: the `169.254.x.x` adapters of the remote PC, the vehicle
  announcement (gateway IP and VIN) and the head unit SVK (`22 F1 01`). The Agent itself refuses every other request.
  The modules open only with the car connected to this PC.
- Setup on this PC: the Tailscale app, signed in; an OAuth client of your tailnet with the `auth_keys` scope and the
  tag `tag:hu-agent` (the suite keeps it encrypted for your Windows user); a tailnet policy that lets your devices reach
  `tag:hu-agent` on TCP 6870 and gives that tag no access to anything.
- For every session the suite creates a one-time, ephemeral, pre-approved auth key valid 60 minutes and an invite code
  that carries it together with a random 32-byte session secret. Both sides prove they hold the secret (HMAC-SHA256,
  both ways) before anything is asked. When the session ends Tailscale removes the Agent's node.

## Build

```
git clone --recursive https://github.com/deathwalker80/hu-suite-plus
dotnet publish src/HuSuite/HuSuite.csproj -c Release -o out
```

Tests of the detection (no car needed): `dotnet run --project tests/HuSuite.Tests -- tests/data/svk-cases.json`.
`tests/data/svk-cases.json` is written by `tests/gen_svk_cases.py` from a checkout of MGU Plus.

Pictures of the suite's own windows at every screen case (Windows only): `dotnet run --project tools/Shots -- shots`.
It fails if a text or a button is cut.

## Licence

PolyForm Noncommercial 1.0.0 (see `LICENSE.md`), like the single apps.

---

# HU Suite Plus (italiano)

Un solo programma Windows per chi lavora su piu' auto: legge che testata e' collegata col cavo ENET e apre il programma
giusto (NBT Companion, NBT Companion Classic, Entry Plus, MGU Plus, e Car Image Plus per l'immagine dell'auto sulle NBT EVO ID6). Le app
singole restano disponibili per chi lavora solo sulla propria auto. Il rilevamento e' in sola lettura: annuncio HSFZ
(UDP 6811) e una sola lettura SVK (`22 F1 01`) per auto. Quello che la tabella non sa lo scegli tu, e la scelta viene
ricordata su quel PC come proposta. Ogni lettura viene salvata in `Documenti\HU-Suite-Plus\units\`.

Sessione remota (beta, sola lettura): per un'auto che non e' al tuo PC. Chi e' all'auto avvia HU Suite Remote Agent
col cavo ENET collegato all'auto e al suo PC; i due programmi si trovano tramite Tailscale. In questa fase a distanza si
legge solo l'identificazione (schede 169.254.x.x, gateway e telaio, SVK della testata): ogni altra richiesta viene
rifiutata dall'Agent. Per ogni sessione la suite crea una chiave Tailscale monouso e temporanea (60 minuti) e un codice
di invito con un segreto casuale; i due programmi dimostrano a vicenda di avere quel segreto prima di qualsiasi
richiesta.
