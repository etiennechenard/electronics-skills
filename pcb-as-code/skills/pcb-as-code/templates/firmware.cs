// The firmware side of the design: the MCU's pin map taken from design.cs
// and the MCU's KiCad symbol, written as a C header, plus the PlatformIO
// runner and the parsers of its test and size output.
//
//   McuPins   pin number -> pin name, read from the MCU's symbol (project
//             library or KiCad's stock one, `extends` followed)
//   PinRules  how net names become C names: prefixes stripped, renames,
//             arrays (DIO1..DIO8 -> PIN_DIO_LIST), module-only extras,
//             reserved GPIOs, the GPIO pattern and its C value
//   PinMap    one row per MCU GPIO: net, GPIO, C name, or spare; Problems
//   Header    firmware/include/pins.h, the one place the firmware reads pins
//
// PlatformIO's runner and output parsers are in pio.cs.
//
// Library file for #:include — types only, no top-level statements. Needs
// sexpr.cs, design.cs and pipeline.cs.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Design;
using Sx;

namespace Firmware;

/// The pins of one symbol: number -> name (the name KiCad shows; for an MCU
/// the GPIO, such as PB12, sometimes with functions after a slash or a hyphen).
public static class McuPins
{
    /// Read `symbol`'s pins from a .kicad_sym file. A symbol that `extends`
    /// another takes its parent's pins.
    public static Dictionary<string, string> FromSymbol(string kicadSym, string symbol)
    {
        var root = (List<object>)Sexpr.Parse(File.ReadAllText(kicadSym));
        var syms = Sexpr.FindAll(root, "symbol").ToDictionary(s => s[1].Txt());
        for (int hops = 0; hops < 8; hops++)
        {
            if (!syms.TryGetValue(symbol, out var s))
                throw new InvalidOperationException($"no symbol {symbol} in {kicadSym}");
            if (Sexpr.Find(s, "extends") is { } ext)
            {
                symbol = ext[1].Txt();
                continue;
            }
            var pins = new Dictionary<string, string>();
            foreach (var unit in Sexpr.FindAll(s, "symbol").Prepend(s))
                foreach (var p in Sexpr.FindAll(unit, "pin"))
                {
                    var num = Sexpr.Find(p, "number")?[1].Txt();
                    var name = Sexpr.Find(p, "name")?[1].Txt();
                    if (num is not null && name is not null)
                        pins.TryAdd(num, name);
                }
            return pins;
        }
        throw new InvalidOperationException($"{symbol}: extends loop in {kicadSym}");
    }

    /// The pins of a library id ("lib:Symbol"), the library found through
    /// pcb/sym-lib-table (${KIPRJMOD} = pcb/), else KiCad's stock symbols
    /// next to kicad-cli (share/kicad/symbols/lib.kicad_sym).
    public static Dictionary<string, string> FromLibId(string pcbDir, string libId, string? kicadCli = null)
    {
        var (nick, name) = libId.Split(':') is [var a, var b] ? (a, b)
            : throw new ArgumentException($"{libId}: not lib:Symbol");
        return FromSymbol(Library(pcbDir, nick, kicadCli), name);
    }

    public static string Library(string pcbDir, string nick, string? kicadCli = null)
    {
        var stock = StockDir(kicadCli);
        var table = Path.Combine(pcbDir, "sym-lib-table");
        if (File.Exists(table))
        {
            var t = (List<object>)Sexpr.Parse(File.ReadAllText(table));
            foreach (var lib in Sexpr.FindAll(t, "lib"))
                if (Sexpr.Find(lib, "name")?[1].Txt() == nick && Sexpr.Find(lib, "uri")?[1].Txt() is { } uri)
                    return Path.GetFullPath(Regex.Replace(uri, @"\$\{(\w+)\}", m => m.Groups[1].Value switch
                    {
                        "KIPRJMOD" => pcbDir,
                        var v when v.EndsWith("_SYMBOL_DIR") => Environment.GetEnvironmentVariable(v) ?? stock,
                        var v => Environment.GetEnvironmentVariable(v) ?? m.Value,
                    }));
        }
        var file = Path.Combine(stock, nick + ".kicad_sym");
        return File.Exists(file) ? file
            : throw new FileNotFoundException($"symbol library {nick}: not in {table} nor in {stock}");
    }

    /// KiCad's stock symbol folder: <install>/share/kicad/symbols, from the
    /// kicad-cli path (<install>/bin/kicad-cli.exe).
    public static string StockDir(string? kicadCli = null)
    {
        kicadCli ??= Environment.GetEnvironmentVariable("KICAD_CLI") ?? @"C:\Program Files\KiCad\10.0\bin\kicad-cli.exe";
        var install = Path.GetDirectoryName(Path.GetDirectoryName(kicadCli)) ?? ".";
        return Path.Combine(install, "share", "kicad", "symbols");
    }
}

/// How the MCU's nets become C names. Edit these in gen_pins.cs.
public sealed record PinRules
{
    /// Prefixes dropped from a net name, the first that matches (T_EOI -> EOI).
    public IReadOnlyList<string> Strip { get; init; } = [];
    /// Net -> C name (tried first), or stripped name -> C name (after Strip).
    public IReadOnlyDictionary<string, string> Rename { get; init; } = new Dictionary<string, string>();
    /// Array bases: C names BASE1..BASEn (or BASE0..) also become
    /// PIN_BASE_LIST (in index order) and PIN_BASE_COUNT.
    public IReadOnlyList<string> Arrays { get; init; } = [];
    /// Pins the module wires itself, with no net in design.cs (a Blue Pill's
    /// PC13 LED): C name -> GPIO. Never listed as spare.
    public IReadOnlyDictionary<string, string> Extra { get; init; } = new Dictionary<string, string>();
    /// GPIOs the firmware must leave alone though they have no net (the
    /// debug port, a boot strap): never spare.
    public IReadOnlyList<string> Reserve { get; init; } = [];
    /// Which pin names are GPIOs; each part of a name is tried (split on
    /// "/", space, parentheses, commas and a hyphen before a letter:
    /// "PA9/USART1_TX", "PA0 (WKUP)", "PB9-IO").
    /// The default fits STM32/AVR-style names (PA0, PB12).
    public string Gpio { get; init; } = @"^P[A-Z]\d{1,2}$";
    /// The C value of a GPIO name: the name itself for Arduino-STM32 (PB12).
    /// For ESP32 (IO12 or GPIO12) set both: Gpio = `^(GPIO|IO)\d+$` (the
    /// default may match another part of the name, "GPIO11/PC6") and this,
    /// `g => Regex.Match(g, @"\d+").Value`.
    public Func<string, string> Value { get; init; } = g => g;
    /// C name prefix.
    public string Prefix { get; init; } = "PIN_";
}

/// One MCU GPIO: its socket or package pin, the GPIO name, the net (null for
/// a spare, an extra or a reserve) and the C name (null for a spare or a
/// reserve).
public sealed record PinRow(string Pin, string Gpio, string? Net, string? Name, bool Reserved = false);

public sealed record PinMap(string Board, string Ref, IReadOnlyList<PinRow> Rows, IReadOnlyList<string> Problems,
    IReadOnlyDictionary<string, IReadOnlyList<PinRow>> Arrays, PinRules Rules)
{
    public IEnumerable<PinRow> Named => Rows.Where(r => r.Name is not null);
    public IEnumerable<PinRow> Spare => Rows.Where(r => r.Name is null && !r.Reserved);
    public IEnumerable<PinRow> Reserved => Rows.Where(r => r.Reserved);

    /// Build the map of `mcu` on `board`, its pin names from `pins`.
    public static PinMap Of(string board, Comp mcu, IReadOnlyDictionary<string, string> pins, PinRules rules)
    {
        var problems = new List<string>();
        var gpio = new Regex(rules.Gpio);
        // a pin with several functions (PA0/WKUP, "PA0 (WKUP)", PB9-IO) is a GPIO when one
        // part matches; a hyphen separates only before a letter (GPIO0-27_VDD is a range)
        static string[] Parts(string name) => [.. Regex.Split(name, @"[/ (),]|-(?=[A-Za-z])").Where(p => p.Length > 0)];
        string? Gpio(string name) => Parts(name).FirstOrDefault(p => gpio.IsMatch(p));
        var rows = new List<PinRow>();
        foreach (var (pin, name) in pins.OrderBy(p => p.Key, Natural.Comparer))
        {
            mcu.Nets.TryGetValue(pin, out var net);
            if (Gpio(name) is not { } g)
            {
                // supply, reset, NC; but an STM32H7's PC2_C carrying a net is a GPIO
                // the pattern missed, and its PC2 would be listed spare
                if (net is not null && Parts(name).Any(p => Regex.IsMatch(p, @"^P[A-Z]\d{1,2}_C$")))
                    problems.Add($"{mcu.Ref} pin {pin} {name} carries net {net}, but PinRules.Gpio rejects it (an analog-switch pad: add (_C)? to Gpio)");
                continue;
            }
            rows.Add(new PinRow(pin, g, net, net is null ? null : CName(net, rules)));
        }
        // a GPIO on two pads (an STM32G0's PA10 on B8 and D6) is one GPIO:
        // one row, the pad with the net, so its other pad is never spare
        var merged = new List<PinRow>();
        foreach (var same in rows.GroupBy(r => r.Gpio))
        {
            var nets = same.Select(r => r.Net).OfType<string>().Distinct().ToList();
            if (nets.Count > 1)
                problems.Add($"{same.Key} carries nets {string.Join(", ", nets)} on pins {string.Join(", ", same.Select(r => r.Pin))}");
            merged.Add(same.FirstOrDefault(r => r.Net is not null) ?? same.First());
        }
        rows = merged;
        // an STM32H7's PC2_C reaches PC2 through an analog switch: with a net
        // on one, the other is in use too, so never spare (reserved instead)
        foreach (var c in rows.Where(r => r.Net is not null && r.Gpio.EndsWith("_C")).ToList())
        {
            int i = rows.FindIndex(r => r.Gpio == c.Gpio[..^2] && r.Net is null);
            if (i >= 0)
                rows[i] = rows[i] with { Reserved = true };
        }
        foreach (var c in rows.Where(r => r.Net is not null && !r.Gpio.EndsWith("_C")).ToList())
        {
            int i = rows.FindIndex(r => r.Gpio == c.Gpio + "_C" && r.Net is null);
            if (i >= 0)
                rows[i] = rows[i] with { Reserved = true };
        }
        if (rows.Count == 0 && pins.Count > 0)
            problems.Add($"no pin of {mcu.Ref}'s symbol matches the GPIO pattern {rules.Gpio} (set PinRules.Gpio for this MCU)");
        foreach (var (pin, net) in mcu.Nets)
            if (!pins.ContainsKey(pin))
                problems.Add($"{mcu.Ref} pin {pin} ({net}): no such pin on the symbol");
        foreach (var (name, g) in rules.Extra)
        {
            int i = rows.FindIndex(r => r.Gpio == g);
            if (i < 0)
                problems.Add($"extra {name} = {g}: no such GPIO on {mcu.Ref}");
            else if (rows[i].Net is { } n)
                problems.Add($"extra {name} = {g}: {g} carries net {n} in design.cs");
            else if (rows[i].Name is { } taken)
                problems.Add($"extra {name} = {g}: {g} is already extra {taken}");
            else if (rows[i].Reserved)
                problems.Add($"extra {name} = {g}: {g} is in use through its _C pad");
            else
                rows[i] = rows[i] with { Name = name };
        }
        foreach (var g in rules.Reserve)
        {
            int i = rows.FindIndex(r => r.Gpio == g);
            if (i < 0)
                problems.Add($"reserve {g}: no such GPIO on {mcu.Ref}");
            else if (rows[i].Net is { } n)
                problems.Add($"reserve {g}: {g} carries net {n} in design.cs");
            else if (rows[i].Name is { } x)
                problems.Add($"reserve {g}: {g} is extra {x}");
            else
                rows[i] = rows[i] with { Reserved = true };
        }
        foreach (var dup in rows.Where(r => r.Net is not null).GroupBy(r => r.Net).Where(g => g.Count() > 1))
            problems.Add($"net {dup.Key} on {dup.Count()} GPIOs: {string.Join(", ", dup.Select(r => r.Gpio))}");
        foreach (var dup in rows.Where(r => r.Name is not null).GroupBy(r => r.Name).Where(g => g.Count() > 1 && g.Select(r => r.Net).Distinct().Count() > 1))
            problems.Add($"C name {rules.Prefix}{dup.Key} from {string.Join(", ", dup.Select(r => r.Net is { } n ? "net " + n : "extra " + r.Gpio))}");
        foreach (var bad in rows.Where(r => r.Name is { } n && !Regex.IsMatch(n, "^[A-Za-z_][A-Za-z0-9_]*$")))
            problems.Add($"{(bad.Net is { } n ? "net " + n : "extra " + bad.Gpio)}: C name {bad.Name} is not an identifier");
        foreach (var key in rules.Rename.Keys)
            if (!mcu.Nets.Values.Any(n => n == key || Strip(n, rules) == key))
                problems.Add($"rename {key}: no such net on {mcu.Ref}");

        var arrays = new Dictionary<string, IReadOnlyList<PinRow>>();
        foreach (var a in rules.Arrays)
        {
            var re = new Regex($"^{Regex.Escape(a)}(\\d+)$");
            var members = rows.Where(r => r.Name is { } n && re.IsMatch(n))
                .Select(r => (Index: int.Parse(re.Match(r.Name!).Groups[1].Value, CultureInfo.InvariantCulture), Row: r))
                .DistinctBy(m => m.Index).OrderBy(m => m.Index).ToList();
            if (members.Count == 0)
                problems.Add($"array {a}: no net named {a}<n>");
            else if (members.Select((m, i) => m.Index - i).Distinct().Count() != 1 || members[0].Index > 1)
                problems.Add($"array {a}: indexes {string.Join(",", members.Select(m => m.Index))} are not consecutive from 0 or 1");
            else
                arrays[a] = [.. members.Select(m => m.Row)];
        }
        return new PinMap(board, mcu.Ref, rows, problems, arrays, rules);
    }

    /// From the design: board's part `mcuRef`, its symbol from the library.
    public static PinMap Of(string pcbDir, string board, string mcuRef, PinRules rules)
    {
        var mcu = DesignModel.Boards[board].Parts().FirstOrDefault(c => c.Ref == mcuRef)
            ?? throw new InvalidOperationException($"no {mcuRef} on board {board} in design.cs");
        return Of(board, mcu, McuPins.FromLibId(pcbDir, mcu.Lib), rules);
    }

    static string Strip(string net, PinRules rules) =>
        rules.Strip.FirstOrDefault(p => net.StartsWith(p, StringComparison.Ordinal) && net.Length > p.Length) is { } p
            ? net[p.Length..] : net;

    /// T_EOI -> EOI; ~{RESET} -> RESET_N; +3V3 -> P3V3; -5V -> M5V; a-b -> A_B.
    public static string CName(string net, PinRules rules)
    {
        if (rules.Rename.TryGetValue(net, out var r)) return r;
        var s = Strip(net, rules);
        if (rules.Rename.TryGetValue(s, out r)) return r;
        s = Regex.Replace(s, @"~\{([^}]*)\}", "$1_N");
        s = s.StartsWith('+') ? "P" + s[1..] : s.StartsWith('-') ? "M" + s[1..] : s;
        s = Regex.Replace(s.ToUpperInvariant(), "[^A-Z0-9_]", "_");
        return char.IsDigit(s[0]) ? "_" + s : s;
    }
}

public static class Header
{
    /// The header's text: one #define per named pin, the arrays, the spares.
    public static string Text(PinMap map, string generator = "pcb/tools/gen_pins.cs")
    {
        var r = map.Rules;
        var sb = new StringBuilder();
        sb.Append($"""
            /* Generated by {generator} from pcb/tools/design.cs (board {map.Board}, {map.Ref})
             * and {map.Ref}'s symbol: do not edit. Change the design or the PinRules in
             * gen_pins.cs, then regenerate (make.cs). */
            #pragma once

            """.ReplaceLineEndings("\n"));
        int w = map.Named.Select(x => x.Name!.Length).DefaultIfEmpty(0).Max() + r.Prefix.Length;
        foreach (var row in map.Named.OrderBy(x => x.Name, Natural.Comparer))
            sb.Append($"#define {(r.Prefix + row.Name).PadRight(w)} {r.Value(row.Gpio),-5} /* {row.Net ?? "on the module"}, {map.Ref} pin {row.Pin} */\n");
        foreach (var (a, rows) in map.Arrays.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            sb.Append($"\n#define {r.Prefix}{a}_COUNT {rows.Count}\n");
            sb.Append($"#define {r.Prefix}{a}_LIST {string.Join(", ", rows.Select(x => r.Value(x.Gpio)))}\n");
        }
        string Listed(IEnumerable<PinRow> rows) =>
            string.Join(", ", rows.OrderBy(x => x.Gpio, Natural.Comparer).Select(x => $"{x.Gpio} ({x.Pin})"));
        sb.Append('\n');
        if (map.Reserved.Any())
            sb.Append(Wrap($"Reserved, never spare ({map.Ref} pin): {Listed(map.Reserved)}"));
        var spare = map.Spare.Select(x => x.Gpio).Order(Natural.Comparer).ToList();
        sb.Append(Wrap($"GPIOs with no net ({map.Ref} pin): " + (spare.Count == 0 ? "none" : Listed(map.Spare))));
        sb.Append($"#define PINS_SPARE_COUNT {spare.Count}\n");
        sb.Append($"#define PINS_SPARE {string.Join(", ", spare.Select(r.Value))}\n");
        return sb.ToString();
    }

    /// A C comment, its words wrapped at 78 columns; "PA5 (15)" stays whole.
    static string Wrap(string text)
    {
        var sb = new StringBuilder("/*");
        int col = 2;
        foreach (var word in text.Replace(" (", "\u0001(").Split(' ').Select(w => w.Replace('\u0001', ' ')))
        {
            if (col + 1 + word.Length > 78)
            {
                sb.Append("\n *");
                col = 2;
            }
            sb.Append(' ').Append(word);
            col += 1 + word.Length;
        }
        return sb.Append(" */\n").ToString();
    }

    /// Write the header when it changed; true when written.
    public static bool Write(string path, PinMap map, string generator = "pcb/tools/gen_pins.cs")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        return Pipeline.Files.WriteIfChanged(path, Text(map, generator));
    }
}

/// Orders PA2 before PA10, pin 2 before pin 10.
public sealed class Natural : IComparer<string?>
{
    public static readonly Natural Comparer = new();

    public int Compare(string? a, string? b)
    {
        var xa = Regex.Split(a ?? "", @"(\d+)");
        var xb = Regex.Split(b ?? "", @"(\d+)");
        for (int i = 0; i < Math.Min(xa.Length, xb.Length); i++)
        {
            int c = long.TryParse(xa[i], out var na) && long.TryParse(xb[i], out var nb)
                ? na.CompareTo(nb) : string.CompareOrdinal(xa[i], xb[i]);
            if (c != 0) return c;
        }
        return xa.Length.CompareTo(xb.Length);
    }
}
