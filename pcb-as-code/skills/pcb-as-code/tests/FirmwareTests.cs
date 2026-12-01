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
        Assert.Contains("C name PIN_SAME from nets A, B", all);
        Assert.Contains("rename GONE: no such net", all);
        Assert.Contains("array DIO: indexes 1,3", all);
        Assert.Contains("array BUS: no net", all);
        var twice = PinMap.Of("b", Mcu(("1", "N"), ("3", "N")), Pins(), new PinRules());
        Assert.Contains("net N on 2 GPIOs: PA0, PA10", twice.Problems.Single());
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
        Assert.Equal(0, TestOutput.Parse("nothing to see").Summaries);
    }

    [Fact]
    public void PioFind_looksOnThePathThenInThePlatformioHome()
    {
        var bin = Path.Combine(_dir, "path");
        var home = Path.Combine(_dir, "home");
        Directory.CreateDirectory(bin);
        var name = OperatingSystem.IsWindows() ? "pio.exe" : "pio";
        Assert.Null(Pio.Find(bin, home));
        var penv = Path.Combine(home, ".platformio", "penv", OperatingSystem.IsWindows() ? "Scripts" : "bin");
        Directory.CreateDirectory(penv);
        File.WriteAllText(Path.Combine(penv, name), "");
        Assert.Equal(Path.Combine(penv, name), Pio.Find(bin, home));
        File.WriteAllText(Path.Combine(bin, name), "");
        Assert.Equal(Path.Combine(bin, name), Pio.Find(bin, home));
    }

    [Fact]
    public void Natural_ordersNumbersByValue() =>
        Assert.Equal(["PA2", "PA10", "PB1"], new[] { "PA10", "PB1", "PA2" }.Order(Natural.Comparer));
}
