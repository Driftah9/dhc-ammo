# DHC Ammo

> ⚠️ **Development phase.** This project is still in active development and changes often. It is not a complete product. Expect rough edges, untested features, and behaviour that shifts between versions. Test on a copy of your save before relying on it.

**DHC = Drone Host Controller.** A standalone Space Engineers Programmable Block script that keeps a ship's weapons loaded and stocked with ammo. Companion to [DHC Home](https://github.com/Driftah9/dhc-home).

- **Script:** [`scripts/DHC_Ammo.cs`](scripts/DHC_Ammo.cs) (current: v0.8)
- **Workshop description:** [`docs/DHC_Ammo_Workshop_Description.txt`](docs/DHC_Ammo_Workshop_Description.txt)
- **Mods required:** none

## What it does

- **Finds your weapons:** asks the game which ammo each weapon accepts and how much fits.
- **Keeps them stocked:** stores the excess in the biggest cargo container on the ship.
- **Restocks at the dock:** while docked by connector, pulls missing ammo from the dock's cargo, weapons first, then ship cargo. Only the construct across your connector is used.
- **Shows status:** ammo on hand vs. wanted per type on the PB screen.
- **Reports to other scripts:** writes `DHC AmmoState` (0-100) and `DHC AmmoStatus` (OK / LOW / EMPTY / NO ROUTE / NO WEAPONS) into its PB's Custom Data. DHC Home reads this to send an empty drone home to reload.
- **Checks routes:** warns when a weapon has no conveyor path from the ammo cargo.

## Setup

Paste the script into its own Programmable Block and compile. On first run it fills the PB's Custom Data under `[DHC Ammo]` with every ammo type your weapons accept. Edit the numbers any time; no recompile.

```
[DHC Ammo]
Pull=true
AutocannonClip=9
Missile200mm=0
;Torpedo_Heavy=0
```

- `0` = off. Above what the weapons hold, the extra is stored in cargo.
- `;Name=0` lines are other ammo the weapons accept. Remove the `;` to use them.
- `Pull=false` stops pulling from docks.

Arguments: `scan` (rescan now), `reset` (forget all numbers and inspect the weapons again).

## Status

Not yet tested in game. Compile-checked against the Programmable Block API.

The full Workshop text is in `docs/DHC_Ammo_Workshop_Description.txt`.
