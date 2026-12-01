using Design;
using Firmware;
using Xunit;

namespace PcbAsCode.Tests;

/// firmware.cs: the pin map from the symbol and the design, the header, and
/// the parsers of PlatformIO's and the test runners' output.
public class FirmwareTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pcbascode-fw-" + Guid.NewGuid().ToString("N")[..8]);

    public FirmwareTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// A six-pin MCU in KiCad 10's library format, pins in two units' worth
    /// of nesting, plus a symbol that extends it.
    internal const string Lib = """
        (kicad_symbol_lib
          (version 20251024)
          (generator "test")
          (symbol "MCU"
            (property "Reference" "U" (at 0 0 0) (effects (font (size 1.27 1.27))))
            (symbol "MCU_0_1"
              (rectangle (start -5 5) (end 5 -5) (stroke (width 0.254) (type default)) (fill (type background))))
            (symbol "MCU_1_1"
              (pin bidirectional line (at -7.62 2.54 0) (length 2.54) (name "PA0" (effects (font (size 1.27 1.27)))) (number "1" (effects (font (size 1.27 1.27)))))
              (pin bidirectional line (at -7.62 0 0) (length 2.54) (name "PA1/USART2_RTS" (effects (font (size 1.27 1.27)))) (number "2" (effects (font (size 1.27 1.27)))))
              (pin bidirectional line (at -7.62 -2.54 0) (length 2.54) (name "PA10" (effects (font (size 1.27 1.27)))) (number "3" (effects (font (size 1.27 1.27)))))
              (pin bidirectional line (at 7.62 2.54 180) (length 2.54) (name "PC13" (effects (font (size 1.27 1.27)))) (number "4" (effects (font (size 1.27 1.27)))))
              (pin power_in line (at 7.62 0 180) (length 2.54) (name "GND" (effects (font (size 1.27 1.27)))) (number "5" (effects (font (size 1.27 1.27)))))
              (pin bidirectional line (at 7.62 -2.54 180) (length 2.54) (name "PA2" (effects (font (size 1.27 1.27)))) (number "6" (effects (font (size 1.27 1.27)))))))
          (symbol "MCU_Big" (extends "MCU")
            (property "Reference" "U" (at 0 0 0) (effects (font (size 1.27 1.27))))))
        """;

    private static Comp Mcu(params (string Pin, string Net)[] nets) =>
        DesignModel.Make("U1", "proj:MCU", "MCU", null, nets.ToDictionary(n => n.Pin, n => n.Net));

    private Dictionary<string, string> Pins(string symbol = "MCU")
    {
        var f = Path.Combine(_dir, "proj.kicad_sym");
        File.WriteAllText(f, Lib);
        return McuPins.FromSymbol(f, symbol);
    }

    [Fact]
    public void FromSymbol_readsNumberToNameAndFollowsExtends()
    {
        var p = Pins();
        Assert.Equal(6, p.Count);
        Assert.Equal("PA1/USART2_RTS", p["2"]);
        Assert.Equal(p, Pins("MCU_Big"));
        Assert.Throws<InvalidOperationException>(() => Pins("Nope"));
    }

    [Fact]
    public void FromLibId_findsTheLibraryThroughTheProjectTable()
    {
        var pcb = Path.Combine(_dir, "pcb");
        Directory.CreateDirectory(Path.Combine(pcb, "lib"));
        File.WriteAllText(Path.Combine(pcb, "lib", "proj.kicad_sym"), Lib);
        File.WriteAllText(Path.Combine(pcb, "sym-lib-table"),
            "(sym_lib_table (version 7)\n  (lib (name \"proj\")(type \"KiCad\")(uri \"${KIPRJMOD}/lib/proj.kicad_sym\")(options \"\")(descr \"\")))\n");
        Assert.Equal("PA10", McuPins.FromLibId(pcb, "proj:MCU")["3"]);
        Assert.Throws<FileNotFoundException>(() => McuPins.FromLibId(pcb, "nolib:X", Path.Combine(_dir, "bin", "kicad-cli.exe")));
        // a library in no table: KiCad's stock folder next to kicad-cli
        var stock = Path.Combine(_dir, "kicad", "share", "kicad", "symbols");
        Directory.CreateDirectory(stock);
        File.WriteAllText(Path.Combine(stock, "stk.kicad_sym"), Lib);
        Assert.Equal("PA10", McuPins.FromLibId(pcb, "stk:MCU", Path.Combine(_dir, "kicad", "bin", "kicad-cli.exe"))["3"]);
    }

    [Fact]
    public void PinMap_stripsRenamesAndListsTheSpares()
    {
        var rules = new PinRules { Strip = ["T_", "MCU_"], Rename = new Dictionary<string, string> { ["USB_DP"] = "USBP" } };
        var map = PinMap.Of("b", Mcu(("1", "T_ATN"), ("2", "MCU_OE"), ("3", "USB_DP"), ("5", "GND")), Pins(), rules);
        Assert.Empty(map.Problems);
        Assert.Equal(["ATN", "OE", "USBP"], map.Named.Select(r => r.Name).Order());
        Assert.Equal("PA1", map.Rows.Single(r => r.Name == "OE").Gpio);   // the part before the slash
        Assert.Equal(["PC13", "PA2"], map.Spare.Select(r => r.Gpio));      // GND is no GPIO
    }

    [Theory]
    [InlineData("~{RESET}", "RESET_N")]
    [InlineData("+3V3", "P3V3")]
    [InlineData("led-red", "LED_RED")]
    [InlineData("1WIRE", "_1WIRE")]
    public void CName_makesAnIdentifier(string net, string name) =>
        Assert.Equal(name, PinMap.CName(net, new PinRules()));

    [Fact]
    public void PinMap_arraysAndExtras()
    {
        var rules = new PinRules { Strip = ["T_"], Arrays = ["DIO"], Extra = new Dictionary<string, string> { ["HEART"] = "PC13" } };
        var map = PinMap.Of("b", Mcu(("3", "T_DIO2"), ("1", "T_DIO1")), Pins(), rules);
        Assert.Empty(map.Problems);
        Assert.Equal(["PA0", "PA10"], map.Arrays["DIO"].Select(r => r.Gpio));
        Assert.Equal("HEART", map.Rows.Single(r => r.Gpio == "PC13").Name);
        Assert.Equal(["PA1", "PA2"], map.Spare.Select(r => r.Gpio));
    }

    [Fact]
    public void PinMap_reportsEveryProblem()
    {
        var rules = new PinRules
        {
            Arrays = ["DIO", "BUS"],
            Extra = new Dictionary<string, string> { ["LED"] = "PA0", ["X"] = "PZ9" },
            Rename = new Dictionary<string, string> { ["GONE"] = "G", ["A"] = "SAME", ["B"] = "SAME" },
        };
        var map = PinMap.Of("b", Mcu(("1", "A"), ("2", "B"), ("3", "DIO1"), ("6", "DIO3"), ("9", "Z")), Pins(), rules);
        var all = string.Join("\n", map.Problems);
        Assert.Contains("pin 9 (Z): no such pin", all);
        Assert.Contains("extra LED = PA0: PA0 carries net A", all);
        Assert.Contains("extra X = PZ9: no such GPIO", all);
        Assert.Contains("C name PIN_SAME from net A, net B", all);
        Assert.Contains("rename GONE: no such net", all);
        Assert.Contains("array DIO: indexes 1,3", all);
        Assert.Contains("array BUS: no net", all);
        var twice = PinMap.Of("b", Mcu(("1", "N"), ("3", "N")), Pins(), new PinRules());
        Assert.Contains("net N on 2 GPIOs: PA0, PA10", twice.Problems.Single());
        // an ESP32-style pattern on an STM32-style symbol matches nothing: a problem, not an empty header
        var esp = PinMap.Of("b", Mcu(("1", "LED")), Pins(), new PinRules { Gpio = @"^(GPIO|IO)\d+$" });
        Assert.Contains("matches the GPIO pattern", Assert.Single(esp.Problems));
        // the ESP32 recipe of pins.md: IO12 / GPIO13 named, the value the number
        var espPins = new Dictionary<string, string> { ["1"] = "IO12", ["2"] = "GPIO13/ADC2_4", ["3"] = "EN", ["4"] = "PA0 (WKUP)" };
        var espMap = PinMap.Of("b", Mcu(("1", "LED"), ("2", "BTN"), ("3", "RST")), espPins,
            new PinRules { Gpio = @"^(GPIO|IO)\d+$", Value = g => System.Text.RegularExpressions.Regex.Match(g, @"\d+").Value });
        Assert.Empty(espMap.Problems);
        var espText = Header.Text(espMap);
        Assert.Matches(@"#define PIN_LED\s+12\b", espText);
        Assert.Matches(@"#define PIN_BTN\s+13\b", espText);
        // a GPIO name followed by its alternate function, in parentheses
        var wkup = PinMap.Of("b", Mcu(("4", "WAKE")), espPins, new PinRules());
        Assert.Equal("PA0", Assert.Single(wkup.Named).Gpio);
        // two Extra names on one GPIO is a problem
        var extra2 = PinMap.Of("b", Mcu(("1", "LED")), Pins(), new PinRules { Extra = new Dictionary<string, string> { ["HEART"] = "PA1", ["BTN"] = "PA1" } });
        Assert.Contains(extra2.Problems, p => p.Contains("extra BTN = PA1") && p.Contains("HEART"));
        // a GPIO on two pads (an STM32G0's PA10 on B8 and D6): one row, never spare while a pad carries a net
        var twoPads = new Dictionary<string, string> { ["B8"] = "PA10/PA12", ["D6"] = "PA10/UCPD1_DBCC2", ["C1"] = "PA11" };
        var aliased = PinMap.Of("b", Mcu(("D6", "TX")), twoPads, new PinRules());
        Assert.Empty(aliased.Problems);
        Assert.Equal("TX", Assert.Single(aliased.Named).Name);
        Assert.DoesNotContain(aliased.Spare, r => r.Gpio == "PA10");
        Assert.Contains(PinMap.Of("b", Mcu(("B8", "TX"), ("D6", "RX")), twoPads, new PinRules()).Problems,
            p => p.Contains("PA10") && p.Contains("TX") && p.Contains("RX"));
        // an STM32H7's PC2_C wired: PC2, behind the analog switch, is never spare
        var h7 = PinMap.Of("b", Mcu(("2", "SENSE")), new Dictionary<string, string> { ["1"] = "PC2", ["2"] = "PC2_C" },
            new PinRules { Gpio = @"^P[A-Z]\d{1,2}(_C)?$" });
        Assert.Empty(h7.Spare);
        Assert.Contains(h7.Reserved, r => r.Gpio == "PC2");
        var h7x = PinMap.Of("b", Mcu(("2", "SENSE")), new Dictionary<string, string> { ["1"] = "PC2", ["2"] = "PC2_C" },
            new PinRules { Gpio = @"^P[A-Z]\d{1,2}(_C)?$", Extra = new Dictionary<string, string> { ["LED"] = "PC2" } });
        Assert.Contains(h7x.Problems, p => p.Contains("in use through its _C pad"));
        var h7r = PinMap.Of("b", Mcu(("1", "SENSE")), new Dictionary<string, string> { ["1"] = "PC2", ["2"] = "PC2_C" },
            new PinRules { Gpio = @"^P[A-Z]\d{1,2}(_C)?$" });   // the other way: a net on PC2 reserves PC2_C
        Assert.Contains(h7r.Reserved, r => r.Gpio == "PC2_C");
        var h7d = PinMap.Of("b", Mcu(("2", "SENSE")), new Dictionary<string, string> { ["1"] = "PC2", ["2"] = "PC2_C" },
            new PinRules());   // the default pattern misses PC2_C: a problem, not a spare PC2
        Assert.Contains(h7d.Problems, p => p.Contains("PinRules.Gpio rejects it"));
        var h7m = PinMap.Of("b", Mcu(("2", "SENSE")), new Dictionary<string, string> { ["1"] = "PC2", ["2"] = "PC2_C/ADC3_INP0" },
            new PinRules());   // a multi-function _C name too
        Assert.Contains(h7m.Problems, p => p.Contains("PinRules.Gpio rejects it"));
        var hy = PinMap.Of("b", Mcu(("1", "SDA")), new Dictionary<string, string> { ["1"] = "PB9-IO/I2C-SDA" }, new PinRules());
        Assert.Equal("PB9", Assert.Single(hy.Rows).Gpio);   // a hyphen separates functions
        var range = PinMap.Of("b", Mcu(("1", "VDD")), new Dictionary<string, string> { ["1"] = "GPIO0-27_VDD" },
            new PinRules { Gpio = @"^(GPIO|IO)\d+$" });
        Assert.Empty(range.Rows);   // a range of GPIOs, not GPIO0
        var notId = PinMap.Of("b", Mcu(("1", "LED")), Pins(), new PinRules { Rename = new Dictionary<string, string> { ["LED"] = "1LED" } });
        Assert.Contains(notId.Problems, p => p.Contains("C name 1LED is not an identifier"));
        var resx = PinMap.Of("b", Mcu(("1", "LED")), Pins(),
            new PinRules { Extra = new Dictionary<string, string> { ["HEART"] = "PC13" }, Reserve = ["PC13"] });
        Assert.Contains(resx.Problems, p => p.Contains("reserve PC13: PC13 is extra HEART"));
        var from2 = PinMap.Of("b", Mcu(("1", "D2"), ("3", "D3")), Pins(), new PinRules { Arrays = ["D"] });
        Assert.Contains(from2.Problems, p => p.Contains("not consecutive from 0 or 1"));
        // a program that is not there: a failed run (127), not a crash
        Assert.Equal(127, Pio.Run(Path.Combine(Path.GetTempPath(), "no-such-program-7f3a"), [], Path.GetTempPath()).Code);
        // pins.md's STM32Cube recipe: a port and a mask
        var hal = PinMap.Of("b", Mcu(("D6", "TX")), twoPads, new PinRules
            { Value = g => $"GPIO{g[1]}, GPIO_PIN_{System.Text.RegularExpressions.Regex.Match(g, @"\d+").Value}" });
        Assert.Matches(@"#define PIN_TX\s+GPIOA, GPIO_PIN_10", Header.Text(hal));
        // an Extra named like a net: the clash names both
        var clash = PinMap.Of("b", Mcu(("1", "LED")), Pins(), new PinRules { Extra = new Dictionary<string, string> { ["LED"] = "PA1" } });
        Assert.Contains(clash.Problems, p => p.Contains("net LED") && p.Contains("extra PA1"));
        // a lower-case C name is an identifier too
        var lower = PinMap.Of("b", Mcu(("1", "LED")), Pins(), new PinRules { Rename = new Dictionary<string, string> { ["LED"] = "led" } });
        Assert.Empty(lower.Problems);
        var reserve = PinMap.Of("b", Mcu(("1", "LED")), Pins(), new PinRules { Reserve = ["PA0", "PZ1"] });
        Assert.Contains("reserve PA0: PA0 carries net LED", string.Join("\n", reserve.Problems));
        Assert.Contains("reserve PZ1: no such GPIO", string.Join("\n", reserve.Problems));
    }

    [Fact]
    public void PinMap_reservedGpiosAreNeverSpare()
    {
        var map = PinMap.Of("ctl", Mcu(("1", "LED")), Pins(), new PinRules { Reserve = ["PA2", "PC13"] });
        Assert.Empty(map.Problems);
        Assert.Equal(["PA1", "PA10"], map.Spare.Select(r => r.Gpio));
        Assert.Equal(["PA2", "PC13"], map.Reserved.Select(r => r.Gpio).Order(Natural.Comparer));
        var text = Header.Text(map);
        Assert.Contains("/* Reserved, never spare (U1 pin): PA2 (6), PC13 (4) */", text);
        Assert.Contains("#define PINS_SPARE PA1, PA10\n", text);
    }

    [Fact]
    public void Header_isTheGoldenTextAndWrittenOnlyOnChange()
    {
        var rules = new PinRules { Strip = ["T_"], Arrays = ["DIO"], Extra = new Dictionary<string, string> { ["HEART"] = "PC13" } };
        var map = PinMap.Of("ctl", Mcu(("1", "T_DIO1"), ("3", "T_DIO2"), ("2", "LED")), Pins(), rules);
        Assert.Equal("""
            /* Generated by pcb/tools/gen_pins.cs from pcb/tools/design.cs (board ctl, U1)
             * and U1's symbol: do not edit. Change the design or the PinRules in
             * gen_pins.cs, then regenerate (make.cs). */
            #pragma once
            #define PIN_DIO1  PA0   /* T_DIO1, U1 pin 1 */
            #define PIN_DIO2  PA10  /* T_DIO2, U1 pin 3 */
            #define PIN_HEART PC13  /* on the module, U1 pin 4 */
            #define PIN_LED   PA1   /* LED, U1 pin 2 */

            #define PIN_DIO_COUNT 2
            #define PIN_DIO_LIST PA0, PA10

            /* GPIOs with no net (U1 pin): PA2 (6) */
            #define PINS_SPARE_COUNT 1
            #define PINS_SPARE PA2

            """.ReplaceLineEndings("\n"), Header.Text(map));
        var h = Path.Combine(_dir, "include", "pins.h");
        Assert.True(Header.Write(h, map));
        Assert.False(Header.Write(h, map));
        var esp = PinMap.Of("ctl", Mcu(("1", "LED")), Pins(), new PinRules { Value = g => g[2..] });
        Assert.Contains("#define PIN_LED 0 ", Header.Text(esp));
    }

    [Fact]
    public void ParseSize_readsPioRunsSizeLines()
    {
        const string output = """
            Checking size .pio\build\bluepill_f103c8\firmware.elf
            Advanced Memory Usage is available via "PlatformIO Home > Project Inspect"
            RAM:   [==        ]  22.9% (used 4684 bytes from 20480 bytes)
            Flash: [=====     ]  48.5% (used 31816 bytes from 65536 bytes)
            ========================= [SUCCESS] Took 4.20 seconds =========================
            """;
        var (ram, flash) = Pio.ParseSize(output);
        Assert.Equal(new Usage("RAM", 4684, 20480), ram);
        Assert.Equal(31816, flash!.Used);
        Assert.InRange(flash.Percent, 48.5, 48.6);
        Assert.Equal((null, null), Pio.ParseSize("Error: build failed"));
        // two envs: the fullest is judged, whichever built last
        var two = Pio.ParseSize("""
            RAM:   [==        ]  20.0% (used 4096 bytes from 20480 bytes)
            Flash: [==========]  95.0% (used 62259 bytes from 65536 bytes)
            RAM:   [=         ]  10.0% (used 2048 bytes from 20480 bytes)
            Flash: [=         ]  10.0% (used 6554 bytes from 65536 bytes)
            """);
        Assert.Equal(62259, two.Flash!.Used);
        Assert.Equal(4096, two.Ram!.Used);
    }

    [Fact]
    public void PioJudge_gatesTheBuildOnItsExitTheSizeLinesAndTheBudget()
    {
        const string ok = """
            RAM:   [==        ]  22.9% (used 4684 bytes from 20480 bytes)
            Flash: [=====     ]  48.5% (used 31816 bytes from 65536 bytes)
            """;
        Assert.Empty(Pio.Judge(0, ok, 90, 80));
        Assert.Equal(["Flash at 48.5 % is over its 40 % budget"], Pio.Judge(0, ok, 40, 80));
        Assert.Equal(["RAM at 22.9 % is over its 20 % budget"], Pio.Judge(0, ok, 90, 20));
        Assert.Equal(["pio run failed (exit 1)"], Pio.Judge(1, "Error", 90, 80));   // no size line after a failed build: one problem
        Assert.Equal(["no Flash line in pio's output", "no RAM line in pio's output"], Pio.Judge(0, "SUCCESS", 90, 80));
    }

    [Fact]
    public void TestOutput_readsPlatformioUnityAndChecksSummaries()
    {
        Assert.Equal(new TestResult(1, 12, 1), TestOutput.Parse("""
            test/test_core/test_main.c:30: test_parse [FAILED]
            12 Tests 1 Failures 0 Ignored
            ================ 12 test cases: 1 failed, 11 succeeded in 00:00:02.105 ================
            """));
        Assert.Equal(new TestResult(2, 13, 0), TestOutput.Parse("""
            3 Tests 0 Failures 0 Ignored
            gpib sim: 10 checks, 0 failures
            """));
        Assert.Equal(new TestResult(1, 1, 1), TestOutput.Parse("1 check, 1 failure"));
        // a PlatformIO summary, then another Unity harness's failures: they still count
        Assert.Equal(new TestResult(1, 3, 2), TestOutput.Parse("==== 3 test cases: 3 succeeded ====\n5 Tests 2 Failures 0 Ignored"));
        // pio test, then another harness: both count
        Assert.Equal(new TestResult(2, 222, 3), TestOutput.Parse("""
            12 Tests 0 Failures 0 Ignored
            ================ 12 test cases: 12 succeeded in 00:00:02.105 ================
            gpib sim: 210 checks, 3 failures
            """));
        Assert.Equal(0, TestOutput.Parse("nothing to see").Summaries);
        Assert.Equal(new TestResult(1, 0, 0), TestOutput.Parse("core: 0 checks, 0 failures"));   // fwtest counts this as a problem
    }

    [Fact]
    public void PioFind_looksOnThePathThenInThePlatformioHome()
    {
        var bin = Path.Combine(_dir, "path");
        var home = Path.Combine(_dir, "home");
        Directory.CreateDirectory(bin);
        var name = OperatingSystem.IsWindows() ? "pio.exe" : "pio";
        Assert.Null(Pio.Find(bin, home, exe: ""));   // "": PLATFORMIO_EXE not consulted
        var penv = Path.Combine(home, ".platformio", "penv", OperatingSystem.IsWindows() ? "Scripts" : "bin");
        Directory.CreateDirectory(penv);
        File.WriteAllText(Path.Combine(penv, name), "");
        Assert.Equal(Path.Combine(penv, name), Pio.Find(bin, home, exe: ""));
        File.WriteAllText(Path.Combine(bin, name), "");
        Assert.Equal(Path.Combine(bin, name), Pio.Find(bin, home, exe: ""));
        var set = Path.Combine(_dir, "pio-elsewhere");
        File.WriteAllText(set, "");
        Assert.Equal(set, Pio.Find(bin, home, exe: set));
    }

    [Fact]
    public void Natural_ordersNumbersByValue() =>
        Assert.Equal(["PA2", "PA10", "PB1"], new[] { "PA10", "PB1", "PA2" }.Order(Natural.Comparer));
}
