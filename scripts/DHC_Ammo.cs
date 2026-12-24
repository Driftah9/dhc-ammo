// DHC Ammo v0.8 - standalone ammo keeper for any ship (works alone, or alongside DHC Home)
// =====================================================================================
// Put this in its own Programmable Block on the ship. Nothing to rename, nothing to set up.
//
// Settings live in THIS PB's Custom Data (one place, no matter how many cargo containers):
//   [DHC Ammo]
//   Pull=true                  pull missing ammo from a docked construct (false = off)
//   AutocannonClip=9           <- EDIT THESE. Active (primary) ammo is listed at the top.
//   Missile200mm=0             default = what the weapons hold. 0 = off. Raise it above that
//                              and the extra sits in cargo (conveyors feed it to the weapons).
//   ;Torpedo_Heavy=0           other ammo the weapons accept. Remove the ';' and set a number.
//   Numbers you set are kept. Numbers still at the default follow the weapons when they change.
//   ;Torpedo=20  ; no weapon on board    a number you set for ammo no weapon uses right now is parked
//                              like this and comes back by itself when a weapon for it is added.
//   Text outside [DHC Ammo] is kept as you wrote it.
//
// What it does
//   1. Finds every weapon on this ship and asks the game which ammo each one accepts
//      (GetAcceptedItems) and how many fit (weapon inventory volume / ammo item volume).
//   2. Stores the excess in the biggest cargo container on this ship (no cargo = weapons and
//      docked stock only).
//   3. While docked (any connector Connected), pulls missing ammo from the DOCK's cargo
//      (only the construct on the other side of our connector, never other docked ships):
//      weapons first, then the cargo on this ship.
//   4. Writes the status into this PB's Custom Data (rewritten each run):
//         DHC AmmoState=<0-100>     lowest have/want % across stocked types
//         DHC AmmoStatus=OK | LOW | EMPTY | NO ROUTE | NO WEAPONS
//   5. Shows the status and have/want per ammo type on this PB's own screen; the weapon/route
//      scan report shows in Detailed Info.
//
// Arguments:  scan  -> rescan now (also happens automatically every ~16 s)
//             reset -> forget every number (yours, parked, remembered defaults) and inspect the
//                      weapons from scratch, exactly like the first run. Use after a big change
//                      to the weapon setup. Pull= is kept. Text outside [DHC Ammo] is kept.
//
// Upgrading from v0.4: the settings in a cargo container's [DHC Ammo] section are read once if
// this PB has none. The old section stays in the cargo as text; delete it by hand when you're happy.
//
// Notes / limits
//   - "Have" counts the ammo anywhere on this ship (weapons + cargo + other inventories).
//   - A weapon's primary ammo = what is loaded in it now, else the first type it accepts.
//   - Conveyor route is checked with CanTransferItemTo(cargo -> weapon).
//     NO ROUTE means cargo ammo can't reach that weapon (no conveyor path / wrong port).
//   - Untested in game as of v0.5. Built against the PB API docs, compile-checked with stubs.

const string VER = "DHC Ammo v0.8";
const string SEC = "[DHC Ammo]";
const int SCAN_EVERY = 10;      // runs between rescans (Update100 ~1.67 s each)
const int MAX_MOVES = 12;       // inventory transfers per run while docked

class AmmoType
{
    public MyItemType T;
    public string Key;          // SubtypeId - what the player edits
    public double Vol;          // m3 per item
    public int Def;             // default want = capacity of the weapons that use it as primary
    public int Want = -1;       // -1 = not set in Custom Data yet
    public double Have;
    public int Users;           // weapons that accept it
}

class Weapon
{
    public IMyUserControllableGun B;
    public IMyInventory Inv;
    public List<MyItemType> Acc = new List<MyItemType>();
    public string Prim = "";    // primary ammo key
    public int Cap;             // how many of the primary fit
    public bool Route = true;
}

List<IMyUserControllableGun> gunList = new List<IMyUserControllableGun>();
List<Weapon> weapons = new List<Weapon>();
Dictionary<string, AmmoType> types = new Dictionary<string, AmmoType>();
List<IMyCargoContainer> cargo = new List<IMyCargoContainer>();
List<IMyTerminalBlock> invBlocks = new List<IMyTerminalBlock>();
List<IMyShipConnector> connectors = new List<IMyShipConnector>();
List<IMyCargoContainer> dockCargo = new List<IMyCargoContainer>();
List<MyItemType> tmpTypes = new List<MyItemType>();
List<MyInventoryItem> tmpItems = new List<MyInventoryItem>();
IMyCargoContainer home;
bool pullEnabled = true;
Dictionary<string, int> parked = new Dictionary<string, int>();    // numbers for ammo no weapon uses now
Dictionary<string, int> lastDef = new Dictionary<string, int>();   // defaults we wrote last time (PB Storage)
int runs = 0, moved = 0;
string lastPull = "", scanInfo = "", sectionText = "";

public Program()
{
    Runtime.UpdateFrequency = UpdateFrequency.Update100;
    foreach (var kv in (Storage ?? "").Split(';'))
    {
        int eq = kv.IndexOf('='), n;
        if (eq > 0 && int.TryParse(kv.Substring(eq + 1), out n)) lastDef[kv.Substring(0, eq)] = n;
    }
    Scan();
}

public void Main(string argument, UpdateType updateSource)
{
    string arg = (argument ?? "").Trim().ToLower();
    if (arg == "reset") { lastDef.Clear(); Storage = ""; Scan(true); }
    else if (arg == "scan" || ++runs % SCAN_EVERY == 0) Scan();
    Count();
    IMyShipConnector dock = DockedTo();
    if (dock != null && pullEnabled) Pull(dock);
    else lastPull = dock == null ? "" : "Docked - pulling is off (Pull=false)";
    Report(dock != null);
}

// ---------------------------------------------------------------- scan
void Scan(bool fresh = false)
{
    weapons.Clear();
    types.Clear();

    GridTerminalSystem.GetBlocksOfType(gunList, g => g.IsSameConstructAs(Me) && g.HasInventory);
    foreach (var g in gunList)
    {
        var w = new Weapon { B = g, Inv = g.GetInventory(0) };
        w.Inv.GetAcceptedItems(w.Acc, t => t.GetItemInfo().IsAmmo);
        if (w.Acc.Count == 0) continue;

        // primary = what's loaded now, else first accepted
        MyItemType prim = w.Acc[0];
        tmpItems.Clear();
        w.Inv.GetItems(tmpItems);
        foreach (var it in tmpItems)
            foreach (var a in w.Acc)
                if (it.Type == a) { prim = a; break; }

        foreach (var a in w.Acc)
        {
            AmmoType at;
            if (!types.TryGetValue(a.SubtypeId, out at))
            {
                at = new AmmoType { T = a, Key = a.SubtypeId, Vol = a.GetItemInfo().Volume };
                types[at.Key] = at;
            }
            at.Users++;
        }
        w.Prim = prim.SubtypeId;
        double vol = types[w.Prim].Vol;
        w.Cap = vol > 0 ? (int)Math.Floor((double)w.Inv.MaxVolume / vol + 1e-6) : 0;
        types[w.Prim].Def += w.Cap;
        weapons.Add(w);
    }

    GridTerminalSystem.GetBlocksOfType(cargo, c => c.IsSameConstructAs(Me) && c.HasInventory);
    GridTerminalSystem.GetBlocksOfType(invBlocks, b => b.IsSameConstructAs(Me) && b.HasInventory);
    GridTerminalSystem.GetBlocksOfType(connectors, c => c.IsSameConstructAs(Me));

    home = null;
    foreach (var c in cargo)
        if (home == null || (double)c.GetInventory(0).MaxVolume > (double)home.GetInventory(0).MaxVolume) home = c;

    parked.Clear();
    if (fresh) ReadSettings(SEC + "\nPull=" + (pullEnabled ? "true" : "false"));   // reset: keep only Pull
    else ReadSettings(Me.CustomData);
    if (!fresh && !Me.CustomData.Contains(SEC))      // v0.4 kept settings in a cargo container: pick them up once
        foreach (var c in cargo) if (c.CustomData.Contains(SEC)) { ReadSettings(c.CustomData); break; }
    foreach (var kv in parked)           // a weapon for a parked number is back: use it again
    {
        AmmoType pt;
        if (types.TryGetValue(kv.Key, out pt) && pt.Want < 0) pt.Want = kv.Value;
    }
    foreach (var w in weapons)
        w.Route = home == null || home.GetInventory(0).CanTransferItemTo(w.Inv, types[w.Prim].T);

    BuildSection();
}

void ReadSettings(string cd)
{
    pullEnabled = true;
    bool inSec = false;
    foreach (var raw in cd.Split('\n'))
    {
        string l = raw.Trim();
        if (l.StartsWith("[")) { inSec = l == SEC; continue; }
        if (inSec && l.StartsWith(";") && l.Contains("; no weapon"))     // parked by us earlier
        {
            string pl = l.Substring(1);
            int sc = pl.IndexOf(';');
            if (sc >= 0) pl = pl.Substring(0, sc);
            int peq = pl.IndexOf('='), pn;
            if (peq > 0 && int.TryParse(pl.Substring(peq + 1).Trim(), out pn) && pn > 0) parked[pl.Substring(0, peq).Trim()] = pn;
            continue;
        }
        if (!inSec || l.StartsWith(";")) continue;
        int eq = l.IndexOf('=');
        if (eq < 0) continue;
        string k = l.Substring(0, eq).Trim(), v = l.Substring(eq + 1).Trim();
        if (k.ToLower() == "pull") { pullEnabled = v.ToLower() != "false" && v != "0"; continue; }
        if (k.StartsWith("Want ")) k = k.Substring(5).Trim();   // old v0.1 format
        int n;
        AmmoType at;
        if (!int.TryParse(v, out n)) continue;
        if (!types.TryGetValue(k, out at)) { if (n > 0) parked[k] = n; continue; }   // weapon gone: park the number
        int ld;
        // a value equal to the default WE wrote last time = not the player's choice -> keep following the default
        if (lastDef.TryGetValue(k, out ld) && ld == n) continue;
        at.Want = Math.Max(0, n);
    }
}

void BuildSection()
{
    var keys = new List<string>(types.Keys);
    keys.Sort();
    // active = weapons use it as primary ammo, or the player already set a number for it
    var sb = new StringBuilder();
    sb.AppendLine(SEC);
    sb.AppendLine("; " + VER + " - edit the numbers. 0 = off. Your numbers are kept.");
    sb.AppendLine("Pull=" + (pullEnabled ? "true" : "false"));
    var off = new List<string>();
    foreach (var k in keys)
    {
        var at = types[k];
        if (at.Def > 0 || at.Want >= 0) sb.AppendLine(k + "=" + Eff(at));
        else off.Add(k);
    }
    if (off.Count > 0)
    {
        sb.AppendLine("; ---- Uncomment for other ammo types ----");
        foreach (var k in off) sb.AppendLine(";" + k + "=0");
    }
    var pk = new List<string>();
    foreach (var kv in parked) if (!types.ContainsKey(kv.Key)) pk.Add(kv.Key);
    if (pk.Count > 0)
    {
        pk.Sort();
        sb.AppendLine("; ---- No weapon for these now - numbers kept ----");
        foreach (var k in pk) sb.AppendLine(";" + k + "=" + parked[k] + "  ; no weapon on board");
    }
    sectionText = sb.ToString();

    // scan report goes to Detailed Info, not into the settings
    var rp = new StringBuilder();
    if (home != null)
    {
        var inv = home.GetInventory(0);
        rp.AppendLine("Ammo home free " + L((double)inv.MaxVolume - (double)inv.CurrentVolume) + " of " + L((double)inv.MaxVolume));
    }
    else rp.AppendLine("No cargo container - excess ammo has nowhere to go");
    var groups = new Dictionary<string, List<Weapon>>();
    var order = new List<string>();
    foreach (var w in weapons)
    {
        string g = w.B.DefinitionDisplayNameText;
        if (!groups.ContainsKey(g)) { groups[g] = new List<Weapon>(); order.Add(g); }
        groups[g].Add(w);
    }
    foreach (var g in order)
    {
        var list = groups[g];
        var w0 = list[0];
        var acc = new List<string>();
        foreach (var a in w0.Acc) acc.Add(a.SubtypeId == w0.Prim ? a.SubtypeId + "*" : a.SubtypeId);
        int noRoute = 0;
        foreach (var w in list) if (!w.Route) noRoute++;
        rp.AppendLine(g + " x" + list.Count + ": " + string.Join(", ", acc) + "  holds " + w0.Cap + " each"
                      + (noRoute > 0 ? "  NO ROUTE x" + noRoute : ""));
    }
    rp.AppendLine("* = primary ammo for that weapon");
    scanInfo = rp.ToString();

    // remember which numbers were defaults (written by us), so a later weapon change can update them
    lastDef.Clear();
    var st = new StringBuilder();
    foreach (var k in keys) if (types[k].Want < 0 && types[k].Def > 0) { lastDef[k] = types[k].Def; st.Append(k + "=" + types[k].Def + ";"); }
    Storage = st.ToString();
}

// Rewrites this PB's Custom Data: our [DHC Ammo] section, then any text the player wrote, then status.
void WritePB(string status)
{
    var keep = new StringBuilder();
    bool inSec = false;
    foreach (var raw in Me.CustomData.Split('\n'))
    {
        string l = raw.TrimEnd('\r');
        string t = l.Trim();
        if (t.StartsWith("[")) inSec = (t == SEC);
        if (inSec) continue;                                   // regenerated below
        if (t.StartsWith("DHC AmmoState=") || t.StartsWith("DHC AmmoStatus=")) continue;
        if (t.StartsWith("; Status - rewritten")) continue;
        if (t.StartsWith("; Set your ammo") || t.StartsWith("; This block is")) continue;   // v0.4 comment
        keep.AppendLine(l);
    }
    string rest = keep.ToString().Trim('\r', '\n', ' ');
    var sb = new StringBuilder();
    sb.Append(sectionText);
    if (rest != "") sb.Append("\n" + rest + "\n");
    sb.Append(status);
    string nw = sb.ToString();
    if (Me.CustomData != nw) Me.CustomData = nw;
}

int Eff(AmmoType at) { return at.Want >= 0 ? at.Want : at.Def; }

// ---------------------------------------------------------------- count / pull
void Count()
{
    foreach (var at in types.Values) at.Have = 0;
    foreach (var b in invBlocks)
    {
        if (b.Closed) continue;
        for (int i = 0; i < b.InventoryCount; i++)
        {
            var inv = b.GetInventory(i);
            foreach (var at in types.Values) at.Have += (double)inv.GetItemAmount(at.T);
        }
    }
}

IMyShipConnector DockedTo()
{
    foreach (var c in connectors)
        if (!c.Closed && c.Status == MyShipConnectorStatus.Connected && c.OtherConnector != null) return c.OtherConnector;
    return null;
}

void Pull(IMyShipConnector dock)
{
    moved = 0;
    GridTerminalSystem.GetBlocksOfType(dockCargo, c => !c.IsSameConstructAs(Me) && c.IsSameConstructAs(dock) && c.HasInventory);
    if (dockCargo.Count == 0) { lastPull = "Docked - dock has no cargo to pull from"; return; }
    int shortTypes = 0, gotTypes = 0;
    foreach (var at in types.Values)
    {
        int need = Eff(at) - (int)Math.Floor(at.Have + 1e-6);
        if (need <= 0) continue;
        shortTypes++;
        int start = need;
        // 1. weapons that use it as primary
        foreach (var w in weapons)
        {
            if (need <= 0 || moved >= MAX_MOVES) break;
            if (w.Prim != at.Key) continue;
            int room = w.Cap - (int)(double)w.Inv.GetItemAmount(at.T);
            if (room > 0) need -= Move(at, w.Inv, Math.Min(room, need));
        }
        // 2. ammo home, 3. any other cargo on this ship
        if (need > 0 && home != null) need -= Move(at, home.GetInventory(0), need);
        foreach (var c in cargo)
        {
            if (need <= 0 || moved >= MAX_MOVES) break;
            if (c != home) need -= Move(at, c.GetInventory(0), need);
        }
        at.Have += start - need;
        if (need < start) gotTypes++;
    }
    lastPull = shortTypes == 0 ? "Docked - full" : "Docked - pulling (" + gotTypes + "/" + shortTypes + " types found at dock)";
}

// move up to n of an ammo type from dock cargo into dst; returns how many moved
int Move(AmmoType at, IMyInventory dst, int n)
{
    int got = 0;
    foreach (var c in dockCargo)
    {
        if (got >= n || moved >= MAX_MOVES) break;
        var src = c.GetInventory(0);
        if (!src.CanTransferItemTo(dst, at.T)) continue;
        tmpItems.Clear();
        src.GetItems(tmpItems, it => it.Type == at.T);
        foreach (var it in tmpItems)
        {
            if (got >= n || moved >= MAX_MOVES) break;
            int take = Math.Min(n - got, (int)Math.Floor((double)it.Amount + 1e-6));
            if (take <= 0) continue;
            double before = (double)dst.GetItemAmount(at.T);
            moved++;
            if (!src.TransferItemTo(dst, it, take)) continue;
            got += (int)Math.Round((double)dst.GetItemAmount(at.T) - before);   // trust what actually arrived
        }
    }
    return got;
}

// ---------------------------------------------------------------- report
void Report(bool docked)
{
    int state = 100, stocked = 0, noRoute = 0;
    bool anyAmmo = false;
    foreach (var at in types.Values)
    {
        if (at.Have > 0) anyAmmo = true;
        int want = Eff(at);
        if (want <= 0) continue;
        stocked++;
        state = Math.Min(state, (int)Math.Floor(Math.Min(1.0, at.Have / want) * 100));
    }
    foreach (var w in weapons) if (!w.Route) noRoute++;
    if (stocked == 0) state = 100;

    string status = weapons.Count == 0 ? "NO WEAPONS"
                  : !anyAmmo ? "EMPTY"
                  : noRoute > 0 ? "NO ROUTE"
                  : state >= 100 ? "OK" : "LOW";
    if (weapons.Count == 0) state = 0;

    WritePB("; Status - rewritten by the script.\nDHC AmmoState=" + state + "\nDHC AmmoStatus=" + status + "\n");

    var sb = new StringBuilder();
    sb.AppendLine(VER);
    sb.AppendLine("Status: " + status + "  (" + state + "%)");
    sb.AppendLine("Weapons: " + weapons.Count);
    sb.AppendLine("Ammo home: " + (home == null ? "NONE - add a cargo container" : home.CustomName));
    if (noRoute > 0) sb.AppendLine("WARN: " + noRoute + " weapon(s) have no conveyor route from the ammo home");
    var keys = new List<string>(types.Keys);
    keys.Sort();
    foreach (var k in keys)
    {
        var at = types[k];
        sb.AppendLine("  " + k + ": " + (int)at.Have + " / " + Eff(at) + (Eff(at) == 0 ? " (off)" : ""));
    }
    if (lastPull != "") sb.AppendLine(lastPull);
    string txt = sb.ToString();
    Echo(txt + "\n" + scanInfo);
    var lcd = Me.GetSurface(0);   // the PB's own screen
    lcd.ContentType = VRage.Game.GUI.TextPanel.ContentType.TEXT_AND_IMAGE;
    lcd.WriteText(txt);
}

string L(double m3) { return (m3 * 1000).ToString("N0") + " L"; }
