using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace UnityTerminal.Tests
{
    public static class InteractiveTerminalTests
    {
        private static int passed;
        public static void Run(string probe, bool native, bool codex)
        {
            passed = 0;
            Check("cursor positioning, CR, erasure and repaint", ScreenEditing);
            Check("alternate buffer restores the original screen", AlternateScreen);
            Check("all chunk boundaries preserve VT state and Unicode", SplitSequences);
            Check("scroll region, editing, resize and bounded history", Scrolling);
            Check("terminal queries and extended colors", QueriesAndColors);
            Check("prefixed CSI m is not SGR and erased cells are not underlined", PrefixedSgrAndErase);
            Check("prefixed CSI s / CSI u do not save or restore the cursor", PrefixedSaveRestoreCursor);
            Check("kitty keyboard flags: push, pop, set, query, display state and Shift+Enter", KittyKeyboard);
            Check("display state sends only new scrollback lines and resyncs a mismatched history", HistoryDelta);
            Check("keyboard encoding, paste and Codex command detection", Keyboard);
            Check("WSL prompts use ConPTY while commands and management stay in PowerShell", WslCommands);
            if (native)
            {
                Check("ConPTY has real console handles, keys, resize and tail output", () => NativeConsole(probe));
                Check("closing a full output queue terminates all worker threads", () => NativeBackpressure(probe));
                Check("job cleanup terminates descendants", () => NativeChildren(probe));
                Check("startup failure can be retried", () => NativeStartupFailure(probe));
                if (codex) Check("installed Codex starts its interactive UI without an agent prompt", CodexStartup);
            }
            Console.WriteLine("PASS: " + passed + " interactive regression groups");
        }
        private static void Check(string name, Action test) { test(); passed++; Console.WriteLine("PASS: " + name); }
        private static void Assert(bool valid, string message) { if (!valid) throw new Exception(message); }
        private static void Equal(string expected, string actual) { if (expected != actual) throw new Exception("Expected [" + expected + "], got [" + actual + "]"); }

        private static void ScreenEditing()
        {
            var screen = new TerminalScreen(20, 5);
            screen.Feed("old text\rnew\x1b[K\r\nsecond\x1b[1;5H!\x1b[2;1H\x1b[2Kdone");
            Equal("new !\ndone", screen.GetText().Replace("\r\n", "\n"));
            screen.Feed("\x1b[2J\x1b[H12345\x1b[1;3H\x1b[2@xx");
            Equal("12xx345", screen.GetText());
            screen.Feed("\x1b[1;3H\x1b[2P");
            Equal("12345", screen.GetText());
        }
        private static void AlternateScreen()
        {
            var screen = new TerminalScreen(20, 5);
            screen.Feed("shell\x1b[?1049h\x1b[Happ\x1b[?25l\x1b[?2004h");
            Assert(screen.Alternate && !screen.CursorVisible && screen.BracketedPaste, "Alternate modes missing");
            Equal("app", screen.GetText());
            screen.Feed("\x1b[?1049l");
            Equal("shell", screen.GetText());
            Assert(screen.CursorX == 5 && screen.LastAlternateText == "app", "Primary cursor or transcript was lost");
        }
        private static void SplitSequences()
        {
            string input = "\x1b]2;test title\x1b\\one\r\n\x1b[38;2;1;2;3m\uD55C\uAE00\U0001f600e\u0301\x1b[0m\x1b[3;4Hyes";
            var reference = new TerminalScreen(30, 6);
            reference.Feed(input);
            for (int split = 0; split <= input.Length; split++)
            {
                var actual = new TerminalScreen(30, 6);
                actual.Feed(input.Substring(0, split)); actual.Feed(input.Substring(split));
                Equal(reference.GetText(), actual.GetText());
                Assert(actual.CursorX == reference.CursorX && actual.CursorY == reference.CursorY && actual.Title == reference.Title, "Chunk boundaries changed state");
            }
            var incremental = new TerminalScreen(30, 6);
            foreach (char c in input) incremental.Feed(c.ToString());
            Equal(reference.GetText(), incremental.GetText());
            ScreenCell[] row = incremental.GetLine(1);
            Assert(row[0].Width == 2 && row[1].Width == 0 && row[4].Width == 2 && row[6].Text == "e\u0301", "Wide/combining glyphs shifted the cells");
        }
        private static void Scrolling()
        {
            var screen = new TerminalScreen(20, 4);
            screen.Feed("top\x1b[2;4r\x1b[2;1Hone\r\ntwo\r\nthree\r\nfour");
            Equal("top\ntwo\nthree\nfour", screen.GetText().Replace("\r\n", "\n"));
            Assert(screen.HistoryCount == 0, "Scroll regions leaked into scrollback");
            screen.Resize(8, 3);
            Assert(screen.Columns == 8 && screen.Rows == 3 && screen.CursorY < 3, "Resize left invalid cursor bounds");
            screen.Reset();
            screen.Feed(new string('\n', 10000));
            Assert(screen.HistoryCount == TerminalScreen.HistoryLimit && TerminalScreen.HistoryLimit == 2000, "Scrollback was not bounded");
        }
        // Claude Code sends xterm modifyOtherKeys (CSI > 4 ; 2 m / CSI > 4 m). Read as SGR they turned on
        // underline, and every blank that was erased afterwards showed an underline.
        private static int UnderlinedCells(TerminalScreen screen)
        {
            int count = 0;
            for (int y = 0; y < screen.Rows; y++)
                foreach (ScreenCell cell in screen.GetLine(y)) if (cell.Style.Underline) count++;
            return count;
        }

        private static void PrefixedSgrAndErase()
        {
            foreach (string sequence in new[] { "\x1b[>4;2m", "\x1b[>4;1m", "\x1b[>4m", "\x1b[?4m" })
            {
                var screen = new TerminalScreen(20, 3);
                screen.Feed(sequence + "ab\x1b[K\r\n\x1b[2K\x1b[5X");
                Assert(UnderlinedCells(screen) == 0, "Prefixed CSI m changed the style: " + sequence.Replace("\x1b", "ESC"));
                Assert(!screen.GetLine(0)[0].Style.Bold, "Prefixed CSI m set bold: " + sequence.Replace("\x1b", "ESC"));
            }
            var underlined = new TerminalScreen(20, 3);
            underlined.Feed("\x1b[4mA\x1b[K\x1b[24m");
            Assert(underlined.GetLine(0)[0].Style.Underline, "Real SGR 4 no longer underlines text");
            Equal("1", UnderlinedCells(underlined).ToString());
            var background = new TerminalScreen(20, 3);
            background.Feed("\x1b[4;44m\x1b[K");
            Assert(background.GetLine(0)[5].Style.Background == TerminalScreen.Palette(4), "Erase lost the current background color");
        }

        // Claude Code pops the kitty keyboard mode with CSI < u at the end of a turn. Read as a cursor restore it
        // moved the cursor to the top left, and the next typed text was drawn on the first row.
        private static void PrefixedSaveRestoreCursor()
        {
            foreach (string sequence in new[] { "\x1b[<u", "\x1b[<1u", "\x1b[>1u", "\x1b[=1;1u" })
            {
                var screen = new TerminalScreen(20, 5);
                screen.Feed("\x1b[4;3H" + sequence + "ab");
                Assert(screen.CursorX == 4 && screen.CursorY == 3 && screen.GetLine(3)[2].Text == "a",
                    "Prefixed CSI u moved the cursor: " + sequence.Replace("\x1b", "ESC"));
            }
            var restore = new TerminalScreen(20, 5);
            restore.Feed("\x1b[2;5H\x1b[s\x1b[4;1H\x1b[?1049s\x1b[u");
            Assert(restore.CursorX == 4 && restore.CursorY == 1, "CSI s / CSI u no longer save and restore the cursor (or CSI ? s saved it)");
        }

        // Claude asks CSI ? u, pushes flag 1 and pops it at exit; while it is set, Shift+Enter must be CSI 13 ; 2 u
        // (the Win32 input sequence reaches such an app as a plain CR through ConPTY).
        // The host sends the window only scrollback lines it does not have yet (TerminalScreen.WriteDisplayState with
        // the receiver's HistoryEpoch/HistoryEnd); anything else gets the whole history.
        private static byte[] Transfer(TerminalScreen source, TerminalScreen target, int epoch, int end)
        {
            var stream = new System.IO.MemoryStream();
            source.WriteDisplayState(new System.IO.BinaryWriter(stream), epoch, end);
            byte[] bytes = stream.ToArray();
            target.ReadDisplayState(new System.IO.BinaryReader(new System.IO.MemoryStream(bytes)));
            return bytes;
        }
        private static void SameHistory(TerminalScreen expected, TerminalScreen actual, string context)
        {
            Assert(expected.HistoryCount == actual.HistoryCount, context + ": history " + actual.HistoryCount + " lines, expected " + expected.HistoryCount);
            Assert(expected.HistoryEpoch == actual.HistoryEpoch && expected.HistoryEnd == actual.HistoryEnd, context + ": history position differs");
            for (int i = 1; i <= expected.HistoryCount; i++)
                Equal(TerminalScreen.LineText(expected.GetLine(0, i)), TerminalScreen.LineText(actual.GetLine(0, i)));
            Equal(expected.GetText(), actual.GetText());
        }
        private static void HistoryDelta()
        {
            var host = new TerminalScreen(40, 5);
            var window = new TerminalScreen(40, 5);
            var text = new StringBuilder();
            for (int i = 0; i < 2600; i++) text.Append("line ").Append(i).Append("\r\n");
            host.Feed(text.ToString());
            Assert(host.HistoryCount == TerminalScreen.HistoryLimit, "history was not bounded at the limit");
            int full = Transfer(host, window, window.HistoryEpoch, -1).Length;
            SameHistory(host, window, "first full state");
            host.Feed("next 1\r\nnext 2\r\nnext 3\r\n");
            int delta = Transfer(host, window, window.HistoryEpoch, window.HistoryEnd).Length;
            SameHistory(host, window, "delta");
            Assert(delta * 20 < full, "delta state was not small: " + delta + " of " + full + " bytes");
            // Nothing new: only the visible page.
            Assert(Transfer(host, window, window.HistoryEpoch, window.HistoryEnd).Length <= delta, "unchanged history was sent again");
            SameHistory(host, window, "no new lines");
            // A screen that does not hold that history refuses the delta and stays as it was.
            var stranger = new TerminalScreen(40, 5);
            stranger.Feed("own text");
            var stream = new System.IO.MemoryStream();
            host.Feed("more\r\n");
            host.WriteDisplayState(new System.IO.BinaryWriter(stream), window.HistoryEpoch, window.HistoryEnd);
            bool refused = false;
            try { stranger.ReadDisplayState(new System.IO.BinaryReader(new System.IO.MemoryStream(stream.ToArray()))); }
            catch (TerminalHistoryMismatchException) { refused = true; }
            Assert(refused && stranger.GetText().Contains("own text") && stranger.HistoryCount == 0, "a mismatched delta changed the screen");
            // A receiver so far behind that its lines left the history gets all of it.
            window = new TerminalScreen(40, 5);
            Transfer(host, window, window.HistoryEpoch, -1);
            int epoch = window.HistoryEpoch, end = window.HistoryEnd;
            var burst = new StringBuilder();
            for (int i = 0; i < 2100; i++) burst.Append("burst ").Append(i).Append("\r\n");
            host.Feed(burst.ToString());
            Transfer(host, window, epoch, end);
            SameHistory(host, window, "receiver behind the history");
            // The alternate screen keeps the main history; lines added after it come as a delta.
            host.Feed("\x1b[?1049hfull screen app");
            Transfer(host, window, window.HistoryEpoch, window.HistoryEnd);
            Assert(window.Alternate && window.HistoryCount == 0 && window.GetText().Contains("full screen app"), "alternate screen state");
            host.Feed("\x1b[?1049lafter 1\r\nafter 2\r\nafter 3\r\nafter 4\r\nafter 5\r\nafter 6\r\n");
            delta = Transfer(host, window, window.HistoryEpoch, window.HistoryEnd).Length;
            SameHistory(host, window, "after the alternate screen");
            Assert(delta * 20 < full, "returning from the alternate screen resent the history");
            // Clearing the scrollback (CSI 3 J) starts a new history.
            int before = window.HistoryEpoch;
            host.Feed("\x1b[3J");
            Transfer(host, window, window.HistoryEpoch, window.HistoryEnd);
            Assert(window.HistoryCount == 0 && window.HistoryEpoch != before, "cleared scrollback was kept");
            host.Feed("x\r\ny\r\nz\r\nw\r\nv\r\nu\r\n");
            Transfer(host, window, window.HistoryEpoch, window.HistoryEnd);
            SameHistory(host, window, "after clearing");
            // Reset (a new app) also starts a new history.
            host.Reset(); host.Feed("fresh");
            Transfer(host, window, window.HistoryEpoch, window.HistoryEnd);
            SameHistory(host, window, "after reset");
            LegacyHost();
        }
        // A host started before history deltas keeps running after an editor update: the editor reads its whole-history
        // screen states, and messages without the new trailing fields keep their old meaning in both directions.
        private static void LegacyHost()
        {
            var writeLine = typeof(TerminalScreen).GetMethod("WriteLine", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var source = new TerminalScreen(10, 2);
            source.Feed("old 1\r\nold 2\r\nold 3\r\nnow");
            var stream = new System.IO.MemoryStream();
            var writer = new System.IO.BinaryWriter(stream);
            writer.Write(10); writer.Write(2); writer.Write(3); writer.Write(1);
            writer.Write(true); writer.Write(2 | (1 << 16)); writer.Write(false); writer.Write(true); writer.Write(false);
            writer.Write("old title"); writer.Write("");
            writer.Write(2);
            writer.Flush();
            for (int i = 2; i >= 1; i--) writeLine.Invoke(null, new object[] { writer, source.GetLine(0, i) });
            for (int y = 0; y < 2; y++) writeLine.Invoke(null, new object[] { writer, source.GetLine(y, 0) });
            writer.Flush();
            var window = new TerminalScreen(10, 2);
            window.ReadDisplayState(new System.IO.BinaryReader(new System.IO.MemoryStream(stream.ToArray())));
            Assert(window.HistoryCount == 2 && window.Title == "old title" && window.CursorShape == 2 && window.KeyboardFlags == 1 && window.BracketedPaste,
                "an old host's screen state was not read");
            for (int i = 1; i <= 2; i++) Equal(TerminalScreen.LineText(source.GetLine(0, i)), TerminalScreen.LineText(window.GetLine(0, i)));
            Equal(source.GetText(), window.GetText());
            // Commands from an editor before history deltas: no known history (send all of it).
            stream = new System.IO.MemoryStream(); writer = new System.IO.BinaryWriter(stream);
            writer.Write(1); writer.Write(2); writer.Write("app"); writer.Write(0); writer.Flush();
            int buffer, screen, epoch, end; string id;
            TerminalHostProtocol.ReadCommands(new System.IO.BinaryReader(new System.IO.MemoryStream(stream.ToArray())), out buffer, out screen, out id, out epoch, out end);
            Assert(buffer == 1 && screen == 2 && id == "app" && end == TerminalHostProtocol.LegacyClient, "old commands were not marked as an earlier editor");
            // Such an editor gets the earlier format: column count first, at most 512 history lines (the last ones).
            var big = new TerminalScreen(20, 3);
            var lines = new StringBuilder();
            for (int i = 0; i < 900; i++) lines.Append("row ").Append(i).Append("\r\n");
            big.Feed(lines.ToString() + "\x1b[>1u");
            stream = new System.IO.MemoryStream();
            big.WriteLegacyDisplayState(new System.IO.BinaryWriter(stream));
            byte[] legacy = stream.ToArray();
            Assert(BitConverter.ToInt32(legacy, 0) == 20, "the earlier format must start with the column count");
            var earlier = new TerminalScreen(20, 3);
            earlier.ReadDisplayState(new System.IO.BinaryReader(new System.IO.MemoryStream(legacy)));
            Assert(earlier.HistoryCount == TerminalScreen.LegacyHistoryLimit && earlier.KeyboardFlags == 1, "the earlier format did not keep the last 512 lines and the modes");
            for (int i = 1; i <= TerminalScreen.LegacyHistoryLimit; i++)
                Equal(TerminalScreen.LineText(big.GetLine(0, i)), TerminalScreen.LineText(earlier.GetLine(0, i)));
            Equal(big.GetText(), earlier.GetText());
            big.Feed("\x1b[?1049halt");
            stream = new System.IO.MemoryStream();
            big.WriteLegacyDisplayState(new System.IO.BinaryWriter(stream));
            earlier.ReadDisplayState(new System.IO.BinaryReader(new System.IO.MemoryStream(stream.ToArray())));
            Assert(earlier.Alternate && earlier.HistoryCount == 0 && earlier.GetText().Contains("alt"), "the earlier format on the alternate screen");
            stream = new System.IO.MemoryStream();
            TerminalHostProtocol.WriteCommands(new System.IO.BinaryWriter(stream), 1, 2, "app", 7, 9, new System.Collections.Generic.List<HostCommand>());
            TerminalHostProtocol.ReadCommands(new System.IO.BinaryReader(new System.IO.MemoryStream(stream.ToArray())), out buffer, out screen, out id, out epoch, out end);
            Assert(epoch == 7 && end == 9, "known history was not sent");
            // State from a host before history deltas: no position (the editor asks for the whole history).
            var state = new HostState { HostPid = 5, InteractiveId = "app", Screen = new byte[] { 1, 2 }, ScreenHistoryEpoch = 3, ScreenHistoryEnd = 4 };
            stream = new System.IO.MemoryStream();
            TerminalHostProtocol.WriteState(new System.IO.BinaryWriter(stream), state);
            HostState read = TerminalHostProtocol.ReadState(new System.IO.BinaryReader(new System.IO.MemoryStream(stream.ToArray())));
            Assert(read.ScreenHistoryEpoch == 3 && read.ScreenHistoryEnd == 4 && read.Screen.Length == 2, "history position was not sent");
            byte[] old = stream.ToArray(); Array.Resize(ref old, old.Length - 8);
            read = TerminalHostProtocol.ReadState(new System.IO.BinaryReader(new System.IO.MemoryStream(old)));
            Assert(read.HostPid == 5 && read.Screen.Length == 2 && read.ScreenHistoryEnd == -1, "an old host's state was misread");
        }

        private static void KittyKeyboard()
        {
            var screen = new TerminalScreen(20, 5);
            var responses = new StringBuilder(); screen.Reply = value => responses.Append(value);
            screen.Feed("\x1b[?u");
            Equal("\x1b[?0u", responses.ToString());
            screen.Feed("\x1b[>1u");
            Assert(screen.KeyboardFlags == 1, "push did not set the flags");
            responses.Length = 0; screen.Feed("\x1b[?u");
            Equal("\x1b[?1u", responses.ToString());
            screen.Feed("\x1b[>3u");
            Assert(screen.KeyboardFlags == 3, "second push did not set the flags");
            screen.Feed("\x1b[<u");
            Assert(screen.KeyboardFlags == 1, "pop did not restore the previous flags");
            screen.Feed("\x1b[=4;2u");
            Assert(screen.KeyboardFlags == 5, "set mode 2 did not add flags");
            screen.Feed("\x1b[=1;3u");
            Assert(screen.KeyboardFlags == 4, "set mode 3 did not remove flags");
            screen.Feed("\x1b[=1u");
            Assert(screen.KeyboardFlags == 1, "set mode 1 did not replace flags");
            // The shell prompt pops everything an app left (CSI < 99 u); popping an empty stack resets to 0.
            screen.Feed("\x1b[>1u\x1b[>1u\x1b[<99u");
            Assert(screen.KeyboardFlags == 0, "popping past the stack did not reset the flags");
            screen.Feed("\x1b[<u");
            Assert(screen.KeyboardFlags == 0, "popping an empty stack changed the flags");
            // The flags travel to the window in the display state, beside the cursor shape and mouse modes.
            screen.Feed("\x1b[>1u\x1b[4 q\x1b[?1002h\x1b[?1006h");
            var copy = new TerminalScreen(20, 5);
            var stream = new System.IO.MemoryStream();
            screen.WriteDisplayState(new System.IO.BinaryWriter(stream));
            stream.Position = 0;
            copy.ReadDisplayState(new System.IO.BinaryReader(stream));
            Assert(copy.KeyboardFlags == 1 && copy.CursorShape == 4 && copy.MouseTracking == 1002 && copy.SgrMouse, "display state lost the flags or the modes beside them");
            screen.Reset();
            Assert(screen.KeyboardFlags == 0, "reset kept the flags");
            // The main and alternate screens keep separate flags and stacks.
            screen.Feed("\x1b[>1u\x1b[?1049h");
            Assert(screen.KeyboardFlags == 0, "the alternate screen inherited the main screen's flags");
            screen.Feed("\x1b[>3u\x1b[>5u\x1b[<u");
            Assert(screen.KeyboardFlags == 3, "the alternate screen's own push and pop failed");
            screen.Feed("\x1b[?1049l");
            Assert(screen.KeyboardFlags == 1, "leaving the alternate screen did not bring back the main screen's flags");
            screen.Feed("\x1b[<u");
            Assert(screen.KeyboardFlags == 0, "the main screen's stack was changed on the alternate screen");
            screen.Feed("\x1b[?1049h\x1b[>1u\x1b[?1049l");
            Assert(screen.KeyboardFlags == 0, "flags an app left on the alternate screen leaked to the main screen");
            screen.Feed("\x1b[?1049h");
            Assert(screen.KeyboardFlags == 0, "a new alternate screen kept the previous one's flags");
            screen.Feed("\x1b[>1u");
            stream = new System.IO.MemoryStream();
            screen.WriteDisplayState(new System.IO.BinaryWriter(stream));
            stream.Position = 0; copy = new TerminalScreen(20, 5);
            copy.ReadDisplayState(new System.IO.BinaryReader(stream));
            Assert(copy.Alternate && copy.KeyboardFlags == 1, "display state did not carry the alternate screen's flags");
            screen.Reset();
            Equal("\x1b[13;2u", TerminalInput.EncodeShiftEnter(false, false, 1));
            Equal("\x1b[13;2u", TerminalInput.EncodeShiftEnter(true, false, 1));
            Equal("\x1b\r", TerminalInput.EncodeShiftEnter(true, false, 4));
            Equal(TerminalInput.Encode(TerminalKey.Enter, '\0', true, false, false, false), TerminalInput.EncodeShiftEnter(false, false, 0));
        }

        private static void QueriesAndColors()
        {
            var screen = new TerminalScreen(30, 10);
            var responses = new StringBuilder(); screen.Reply = value => responses.Append(value);
            screen.Feed("\x1b[3;4H\x1b[6n\x1b[5n\x1b[c\x1b[?u\x1b]11;?\a\x1b[18t");
            Assert(responses.ToString().Contains("\x1b[3;4R") && responses.ToString().Contains("\x1b[?0u") && responses.ToString().Contains("\x1b[8;10;30t"), "Required terminal queries were not answered");
            screen.Feed("\x1b[H\x1b[38;2;1;2;3;48;5;196;1;3;4;7mX\x1b[0mY");
            ScreenStyle style = screen.GetLine(0)[0].Style;
            Assert(style.Foreground == 0x010203 && style.Background == 0xff0000 && style.Bold && style.Italic && style.Underline && style.Inverse, "SGR attributes are incorrect");
            Assert(screen.GetLine(0)[1].Style.Equals(ScreenStyle.Default), "SGR reset failed");
            screen.Feed("\x1b[2;1H\x1b[1;2mF\x1b[22mN");
            Assert(screen.GetLine(1)[0].Style.Dim && screen.GetLine(1)[0].Style.Bold && !screen.GetLine(1)[1].Style.Dim && !screen.GetLine(1)[1].Style.Bold, "SGR 2 faint or its 22 reset is incorrect");

            // Mouse reporting modes, as Codex sets them (ESC [ ? 1003 ; 1006 h).
            var mouse = new TerminalScreen(20, 4);
            Assert(mouse.MouseTracking == 0 && !mouse.SgrMouse, "Mouse reporting is off by default");
            mouse.Feed("\x1b[?1049h\x1b[?1003;1006h");
            Assert(mouse.MouseTracking == 1003 && mouse.SgrMouse && mouse.Alternate, "DECSET 1003;1006 not tracked");
            mouse.Feed("\x1b[?1002h"); Assert(mouse.MouseTracking == 1002, "DECSET 1002 not tracked");
            mouse.Feed("\x1b[?1000l"); Assert(mouse.MouseTracking == 1002, "Resetting another mode turned reporting off");
            mouse.Feed("\x1b[?1002l\x1b[?1006l"); Assert(mouse.MouseTracking == 0 && !mouse.SgrMouse, "DECRST did not turn reporting off");
            mouse.Feed("\x1b[?1000h\u001bc"); Assert(mouse.MouseTracking == 0, "Reset (RIS) kept mouse reporting");   // "\x1bc" would be U+01BC
            // Reports: SGR and legacy forms, 0-based cells in, 1-based out.
            Equal("\x1b[<0;4;3M", TerminalInput.EncodeMouse(0, false, false, false, false, false, 3, 2, true));
            Equal("\x1b[<0;4;3m", TerminalInput.EncodeMouse(0, true, false, false, false, false, 3, 2, true));
            Equal("\x1b[<32;6;3M", TerminalInput.EncodeMouse(0, false, true, false, false, false, 5, 2, true));
            Equal("\x1b[<64;1;1M", TerminalInput.EncodeMouse(64, false, false, false, false, false, 0, 0, true));
            Equal("\x1b[<17;2;2M", TerminalInput.EncodeMouse(1, false, false, false, false, true, 1, 1, true));   // Ctrl + middle
            Equal("\x1b[M" + (char)32 + (char)36 + (char)35, TerminalInput.EncodeMouse(0, false, false, false, false, false, 3, 2, false));
            Equal("\x1b[M" + (char)35 + (char)36 + (char)35, TerminalInput.EncodeMouse(0, true, false, false, false, false, 3, 2, false));   // legacy release = 3
            Equal("\x1b[M" + (char)32 + (char)255 + (char)33, TerminalInput.EncodeMouse(0, false, false, false, false, false, 400, 0, false)); // clamped

            // URLs for Ctrl+click: the URL covering an index, without sentence punctuation or unmatched brackets.
            Equal("https://example.com/a?b=1#c", Url("see https://example.com/a?b=1#c.", 10));
            Equal("https://example.com/a?b=1#c", Url("see https://example.com/a?b=1#c.", 4));       // on the scheme
            Equal("<none>", Url("see https://example.com/a.", 25));                                  // the trailing dot
            Equal("<none>", Url("see https://example.com/a.", 2));                                   // before it
            Equal("https://en.wikipedia.org/wiki/Foo_(bar)", Url("(https://en.wikipedia.org/wiki/Foo_(bar))", 10));
            Equal("https://a.com/x", Url("[link](https://a.com/x)", 10));
            Equal("http://localhost:8080/p", Url("\"http://localhost:8080/p\",", 5));
            Equal("https://b.com", Url("https://a.com,https://b.com", 20));                         // touching URLs
            Equal("https://a.com", Url("https://a.com,https://b.com", 3));
            Equal("https://x.io/y", Url("<color=#4fc1ff>https://x.io/y</color>", 20));               // rich text tags end it
            Equal("https://x.io/y", Url("│https://x.io/y│", 5));                                     // TUI frame
            Equal("<none>", Url("ftp://x.io/y", 3));
            Equal("<none>", Url("https://", 3));
            Equal("<none>", Url("plain text", 3));
            Equal("https://한글.kr/경로", Url("https://한글.kr/경로 끝", 9));
            // A scheme inside a URL (redirect target, path) stays part of it wherever the click is.
            const string redirect = "https://example.com/redirect?target=https://other.example/path&mode=1";
            foreach (int at in new[] { 3, redirect.IndexOf("target"), redirect.IndexOf("other"), redirect.Length - 1 })
                Equal(redirect, Url(redirect + " next", at));
            const string inPath = "https://example.com/docs/http://localhost:8080/example";
            Equal(inPath, Url(inPath, 5));
            Equal(inPath, Url(inPath, inPath.IndexOf("localhost")));
            Equal("https://x.io/a", Url("--url=https://x.io/a", 10));                                // after a prefix
            Equal("<none>", Url("--url=https://x.io/a", 2));                                         // on the prefix
            Equal("https://b.com", Url("https://a.com;https://b.com", 20));                         // ; separates
        }

        private static string Url(string text, int index)
        {
            int start, length;
            string url = TerminalInput.FindUrl(text, index, out start, out length);
            if (url != null && text.Substring(start, length) != url) throw new Exception("FindUrl start/length do not match its URL");
            return url ?? "<none>";
        }
        private static void Keyboard()
        {
            Equal("\x03", TerminalInput.Encode(TerminalKey.Character, 'c', false, false, true, false));
            Equal("\x1b[A", TerminalInput.Encode(TerminalKey.Up, '\0', false, false, false, false));
            Equal("\x1bOA", TerminalInput.Encode(TerminalKey.Up, '\0', false, false, false, true));
            Equal("\x1b[1;5D", TerminalInput.Encode(TerminalKey.Left, '\0', false, false, true, false));
            Equal("\x1b[Z", TerminalInput.Encode(TerminalKey.Tab, '\t', true, false, false, false));
            // Click-to-move: Left/Right per glyph on the cursor row.
            var ascii = new TerminalScreen(20, 2); ascii.Feed("> abc def");
            Equal(string.Concat(System.Linq.Enumerable.Repeat("\x1b[D", 5)), TerminalInput.CursorMoveKeys(ascii.GetLine(0), 9, 4, false));
            Equal("\x1b[C\x1b[C", TerminalInput.CursorMoveKeys(ascii.GetLine(0), 2, 4, false));
            Equal("\x1bOD", TerminalInput.CursorMoveKeys(ascii.GetLine(0), 5, 4, true));
            Equal("", TerminalInput.CursorMoveKeys(ascii.GetLine(0), 9, 9, false));
            Equal("", TerminalInput.CursorMoveKeys(ascii.GetLine(0), 9, 15, false)); // past the text: stays at the end
            Equal("\x1b[C\x1b[C", TerminalInput.CursorMoveKeys(ascii.GetLine(0), 7, 19, false)); // clamped to just after "f"
            var spaces = new TerminalScreen(20, 2); spaces.Feed("> abc   ");           // typed trailing spaces end at column 8
            Equal("\x1b[C\x1b[C\x1b[C", TerminalInput.CursorMoveKeys(spaces.GetLine(0), 2, 8, false));    // unknown reach: clamped after "c"
            Equal(string.Concat(System.Linq.Enumerable.Repeat("\x1b[C", 6)), TerminalInput.CursorMoveKeys(spaces.GetLine(0), 2, 8, false, 8)); // reached: spaces count
            Equal(string.Concat(System.Linq.Enumerable.Repeat("\x1b[C", 6)), TerminalInput.CursorMoveKeys(spaces.GetLine(0), 2, 15, false, 8)); // never past the reach
            // Typed trailing spaces (TerminalInput.TrailingSpaces): keys sent, screen echoes, repaints.
            // paint(screen, tracker, settled) is what the view does on each repaint.
            Action<TerminalScreen, TerminalInput.TrailingSpaces, bool> paint = (s, t, settled) => t.OnRepaint(s.CursorY, s.CursorX, s.GetLine(s.CursorY), settled);
            Func<TerminalScreen> typedScreen = () => { var s = new TerminalScreen(30, 3); s.Feed("> abc   "); return s; };   // cursor 8, text end 5
            Func<TerminalScreen, TerminalInput.TrailingSpaces> settledOn = s => { var t = new TerminalInput.TrailingSpaces(); paint(s, t, true); return t; };
            const string left3 = "\x1b[D\x1b[D\x1b[D";
            {
                var s = typedScreen(); var t = settledOn(s);
                Equal("3", t.Count.ToString());
                t.OnSent(left3 + left3); s.Feed("\x1b[6D"); paint(s, t, false);
                t.OnSent("\x1b[3~"); s.Feed("\x1b[P"); paint(s, t, false); paint(s, t, true);
                Equal("3", t.Count.ToString());                                        // Delete "a" at the start: spaces stay
            }
            {
                var s = typedScreen(); var t = settledOn(s);
                t.OnSent("\x7f\x7f\x7f"); paint(s, t, false);                     // repaint before the echo
                s.Feed("\b \b"); paint(s, t, false); s.Feed("\b \b\b \b"); paint(s, t, true);
                Equal("0", t.Count.ToString());                                        // Backspace the spaces, echoed in parts
            }
            {
                var s = typedScreen(); var t = settledOn(s);
                t.OnSent(left3); s.Feed("\x1b[3D"); t.OnSent("\x7f"); s.Feed("\b\x1b[P"); paint(s, t, true);
                Equal("3", t.Count.ToString());                                        // Backspace "c" just before the spaces
            }
            {
                var s = typedScreen(); var t = settledOn(s);
                t.OnSent(left3); s.Feed("\x1b[3D"); t.OnSent("\x1b[3~"); s.Feed("\x1b[P"); paint(s, t, true);
                Equal("2", t.Count.ToString());                                        // Delete the first space from there
            }
            {
                var s = new TerminalScreen(30, 3); s.Feed("> abc"); var t = settledOn(s);
                t.OnSent(" "); t.OnSent("\x7f");
                s.Feed(" "); paint(s, t, false); s.Feed("\b \b"); paint(s, t, false); paint(s, t, true);
                Equal("0", t.Count.ToString());                                        // space and Backspace echoed separately
            }
            {
                var s = typedScreen(); var t = settledOn(s);
                t.OnSent("\x1b[D\x1b[D" + "x");
                Equal("2", t.Count.ToString());                                        // "x" typed after one space
                t.OnSent("\r"); Equal("0", t.Count.ToString());                         // submitted
            }
            {
                var s = typedScreen(); var t = settledOn(s);
                t.OnSent("\x1b[H\x7f"); Equal("2", t.Count.ToString());                // position unknown: only lowers
                t.OnSent("\x1b[1;5C "); Equal("2", t.Count.ToString());
                t.OnSent("\x1b[F\x7f"); Equal("1", t.Count.ToString());                // End is known again
            }
            {
                var s = typedScreen(); var t = settledOn(s);
                t.OnSent("\x1b[C"); Equal("0", t.Count.ToString());                    // Right at the end may accept a suggestion
                s = typedScreen(); t = settledOn(s);
                s.Feed("\r\x1b[K> ab"); paint(s, t, true); Equal("0", t.Count.ToString());  // app redrew the row itself
                s = typedScreen(); t = settledOn(s);
                s.Feed("\r\n"); paint(s, t, true); Equal("0", t.Count.ToString());           // another row
            }
            {
                var s = new TerminalScreen(30, 3); s.Feed("> \uD55C\uAE00  "); var t = settledOn(s);   // text end 6, cursor 8
                Equal("2", t.Count.ToString());
                t.OnSent(left3 + "\x1b[3~"); s.Feed("\x1b[3D\x1b[2P"); paint(s, t, true);   // Delete the wide glyph before the spaces
                Equal("2", t.Count.ToString());
            }
            {
                var t = new TerminalInput.TrailingSpaces();
                Assert(t.OnSent("\x1b[D\x1b[C\x1bOD\x1b[1;5D\x1b[F\x1b[H") == false, "Navigation is not an edit");
                Assert(t.OnSent(" ") && t.OnSent("\x7f") && t.OnSent("\x1b[3~") && t.OnSent("\r"), "Spaces, deletions and resets are edits");
            }
            // Multi-line input blocks, laid out as the real apps draw them (captured from Claude Code and Codex).
            Func<TerminalScreen, string> block = s =>
            {
                int top, bottom, start;
                bool found = TerminalInput.InputBlock(r => s.GetLine(r), s.Rows, s.CursorY, out top, out bottom, out start);
                return found ? top + "-" + bottom + "@" + start : "none";
            };
            const string rule = "\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500";
            var claude = new TerminalScreen(40, 12);
            // Claude Code puts a no-break space (U+00A0) after its prompt mark.
            claude.Feed("output\r\n" + rule + "\r\n\u276f\u00a0alpha beta\r\n  gamma\r\n\r\n  second\r\n" + rule + "\r\n  status line\x1b[6;9H"); // cursor on "  second"
            Equal("2-5@2", block(claude));                                  // between the rules, blank row included
            claude.Feed("\x1b[5;3H"); Equal("2-5@2", block(claude));         // cursor on the blank row
            var codex = new TerminalScreen(40, 12);
            codex.Feed("\r\n\u203a alpha beta\r\n  lambda\r\n  second\r\n\r\n  model status\x1b[3;5H");   // cursor on "  lambda"
            Equal("1-3@2", block(codex));                                   // prompt row down to the last indented row
            var shell = new TerminalScreen(40, 6); shell.Feed("PS C:\\> dir\r\nPS C:\\> ab");
            Equal("none", block(shell));                                    // no known layout: cursor row only
            var bordered = new TerminalScreen(40, 8);
            bordered.Feed("\u276f old prompt\r\n" + rule + "\r\n  not input\x1b[3;3H");   // a rule between the cursor and the prompt
            Equal("none", block(bordered));
            // knownBottom: the lowest row the cursor rested on. It extends only a Codex-style input, never past a rule.
            Func<TerminalScreen, int, string> blockKnown = (s, known) =>
            {
                int top, bottom, start;
                bool found = TerminalInput.InputBlock(r => s.GetLine(r), s.Rows, s.CursorY, known, out top, out bottom, out start);
                return found ? top + "-" + bottom + "@" + start : "none";
            };
            var shrunk = new TerminalScreen(40, 8);
            shrunk.Feed(rule + "\r\n❯ alpha\r\n" + rule + "\r\n  status\x1b[2;8H");               // was two rows; now one
            Equal("1-1@2", blockKnown(shrunk, 2));                          // a bordered input ignores the remembered row
            var codexBlank = new TerminalScreen(40, 8);
            codexBlank.Feed("\r\n› alpha\r\n\r\n  beta\r\n\r\n  model status\x1b[2;8H");          // cursor on the first row
            Equal("1-1@2", blockKnown(codexBlank, -1));                     // the blank row ends it on screen alone
            Equal("1-3@2", blockKnown(codexBlank, 3));                      // the cursor rested on "beta"
            var codexRule = new TerminalScreen(40, 8);
            codexRule.Feed("› alpha\r\n\r\n" + rule + "\r\n  beta\x1b[1;8H");
            Equal("0-1@2", blockKnown(codexRule, 3));                       // never past a rule
            // Double-click word bounds: separators keep paths and identifiers whole.
            Func<string, int, string> word = (text, x) =>
            {
                var s = new TerminalScreen(60, 2); s.Feed(text);
                int start, end; TerminalInput.WordBounds(s.GetLine(0), x, out start, out end);
                return start + "-" + end;
            };
            Equal("4-23", word("see C:\\Work\\file-name.cs now", 8));     // path with \ . - : stays one word
            Equal("0-2", word("abc(def)", 1));
            Equal("4-6", word("abc(def)", 5));
            Equal("3-3", word("abc(def)", 3));                             // a single separator
            Equal("2-5", word("ab    cd", 4));                              // a run of spaces
            Equal("2-9", word("> \uD55C\uAE00\uC785\uB825 x", 4));       // wide glyphs: 4 glyphs, cells 2-9
            // Faint suggestion after the cursor (Claude's next-prompt suggestion, PSReadLine prediction) is not input:
            // clicking on it must not send Right, which would accept it.
            var ghost = new TerminalScreen(40, 2); ghost.Feed("> \x1b[2mrun the tests\x1b[22m\x1b[1;3H");   // empty input, cursor at 2
            Equal("", TerminalInput.CursorMoveKeys(ghost.GetLine(0), 2, 10, false));
            Equal("1", TerminalInput.TextEnd(ghost.GetLine(0), 2).ToString());      // just after ">"
            Equal("15", TerminalInput.TextEnd(ghost.GetLine(0), 15).ToString());    // cursor after it: counted (not a suggestion)
            var predicted = new TerminalScreen(40, 2); predicted.Feed("> git sta\x1b[2mtus\x1b[22m\x1b[1;10H");   // typed "git sta", cursor at 9
            Equal("", TerminalInput.CursorMoveKeys(predicted.GetLine(0), 9, 11, false));
            Equal("\x1b[D\x1b[D\x1b[D", TerminalInput.CursorMoveKeys(predicted.GetLine(0), 9, 6, false));
            var faintInput = new TerminalScreen(40, 2); faintInput.Feed("> \x1b[2mab\x1b[22mcd");          // faint text before the cursor still counts
            Equal("\x1b[D\x1b[D\x1b[D", TerminalInput.CursorMoveKeys(faintInput.GetLine(0), 6, 3, false));
            var wide = new TerminalScreen(20, 2); wide.Feed("> 한글ab");      // 한 = cells 2-3, 글 = 4-5
            Equal("\x1b[D\x1b[D\x1b[D\x1b[D", TerminalInput.CursorMoveKeys(wide.GetLine(0), 8, 3, false)); // right half of 한 -> before 한
            Equal("\x1b[C\x1b[C", TerminalInput.CursorMoveKeys(wide.GetLine(0), 2, 4, false) + TerminalInput.CursorMoveKeys(wide.GetLine(0), 4, 6, false));
            // Backspace deletes a character; Ctrl+Backspace deletes the previous word as ^W.
            Equal("\x7f", TerminalInput.Encode(TerminalKey.Backspace, '\0', false, false, false, false));
            Equal("\x17", TerminalInput.Encode(TerminalKey.Backspace, '\0', false, false, true, false));
            Equal("\x1b\x7f", TerminalInput.Encode(TerminalKey.Backspace, '\0', false, true, false, false));
            // Shift+Enter: only sessions started as Claude or Codex get ESC CR (their composers insert a
            // newline for it). Everything else keeps the Win32 input sequence: Vim also uses the alternate
            // screen but would leave insert mode on the ESC, and PSReadLine would clear the line.
            string win32ShiftEnter = TerminalInput.Encode(TerminalKey.Enter, '\0', true, false, false, false);
            Equal("\x1b\r", TerminalInput.EncodeShiftEnter(true, false));
            Equal(win32ShiftEnter, TerminalInput.EncodeShiftEnter(false, false));
            foreach (string command in new[] { "claude", "claude --resume", "codex", "codex.cmd resume --last",
                "& \"C:\\Program Files\\Claude\\claude.exe\" --continue", "wsl -e codex", "wsl -d Ubuntu -- claude", "wsl.exe --exec claude",
                // Arguments may use PowerShell variables or expressions; only the program name decides.
                "claude --add-dir \"$PWD\"", "claude --add-dir $env:TEMP", "codex -C \"$(Get-Location)\"", "wsl -e claude --add-dir \"$HOME\"",
                // Parentheses inside a quoted literal path are plain characters, not expressions.
                "& 'C:\\Program Files (x86)\\Claude\\claude.exe' --continue", "& \"C:\\Program Files (x86)\\Claude\\claude.exe\" --continue",
                "'C:\\Tools (dev)\\codex.cmd'" })
                Assert(TerminalInput.UsesAltEnterForNewline(command), "Expected ESC CR newline for: " + command);
            foreach (string command in new[] { "", "wsl", "wsl -d Ubuntu", "vim", "wsl -e vim -Nu NONE", "wsl --exec vim", "python -i",
                "pwsh", "less README.md", "claudette", "my-codex-wrapper",
                // The program itself (or its position after wsl options) comes from a variable: unknown.
                "& $claudePath", "$env:EDITOR README.md", "wsl -d $distro -e claude",
                "& \"$env:LOCALAPPDATA\\claude.exe\"", "& (Get-Command claude).Source", "& `$x" })
                Assert(!TerminalInput.UsesAltEnterForNewline(command), "Expected Win32 Shift+Enter for: " + command);
            Equal("\x1b[200~one\ntwo[201~\x1b[201~", TerminalInput.Paste("one\r\ntwo\x1b[201~", true));
            Assert(TerminalInput.IsCodexCommand("codex") && TerminalInput.IsCodexCommand("codex resume") &&
                TerminalInput.IsCodexCommand("& 'C:/some folder/codex.exe' --help") && !TerminalInput.IsCodexCommand("echo codex"), "Codex detection is incorrect");
            Equal("\"a\\\"b\\\\\"", TerminalPlatform.QuoteArgument("a\"b\\"));
        }

        private static void WslCommands()
        {
            foreach (string command in new[] {
                "wsl", "WSL.EXE", "wsl -d Ubuntu", "wsl --distribution 'Ubuntu Test' --user root",
                "wsl --cd ~", "wsl ~", "wsl --distribution=Ubuntu --cd=/tmp", "wsl --system",
                "& 'C:/Windows/System32/wsl.exe' -d Ubuntu", "wsl -e bash", "wsl --exec /bin/bash --login",
                "wsl -- bash -i", "wsl zsh", "wsl -d Ubuntu -- codex", "wsl -e codex resume" })
                Assert(TerminalInput.IsInteractiveWslCommand(command), "WSL prompt did not use ConPTY: " + command);
            foreach (string command in new[] {
                "echo wsl", "wsl-not-a-command", "wsl --list", "wsl -l -v", "wsl --status", "wsl --version",
                "wsl --help", "wsl --install", "wsl --update", "wsl --shutdown", "wsl --terminate Ubuntu",
                "wsl --unregister Ubuntu", "wsl uname -a", "wsl -d Ubuntu --exec uname -a", "wsl bash -lc 'echo hello'",
                "wsl -d", "wsl --user", "wsl --cd=", "wsl --exec", "wsl -d ''", "wsl; echo done",
                "wsl | Out-String", "wsl > output.txt", "wsl $distribution", "wsl -d \"$distribution\"", "wsl -d 'unfinished" })
                Assert(!TerminalInput.IsInteractiveWslCommand(command), "Noninteractive command was diverted: " + command);
        }

        private static void NativeConsole(string probe)
        {
            using (var session = ConPtySession.StartProcess(probe, "", Path.GetDirectoryName(probe), 80, 24))
            {
                var screen = Attach(session, 80, 24);
                WaitFor(session, screen, "READY|TTY:False:False");
                Send(session, "\x1b[A\t\x03\r\x7f");
                WaitFor(session, screen, "KEY:Backspace");
                string text = screen.GetTranscript();
                Assert(text.Contains("KEY:UpArrow") && text.Contains("KEY:Tab") && text.Contains("KEY:C:3:Control") && text.Contains("KEY:Enter"), "ConPTY did not deliver real console key events: " + text);
                Send(session, TerminalInput.Encode(TerminalKey.Enter, '\0', true, false, false, false));
                WaitFor(session, screen, "KEY:Enter:13:Shift");
                Send(session, TerminalInput.Encode(TerminalKey.PageUp, '\0', false, false, false, false) +
                    TerminalInput.Encode(TerminalKey.PageDown, '\0', false, false, false, false));
                WaitFor(session, screen, "KEY:PageDown");
                Assert(screen.GetTranscript().Contains("KEY:PageUp"), "Application scroll did not deliver console page keys");
                session.Resize(100, 30); screen.Resize(100, 30); Send(session, "r");
                WaitFor(session, screen, "SIZE:100:30");
                Send(session, "\x04");
                DrainExit(session, screen);
                Assert(screen.GetTranscript().Contains("TAIL-BEFORE-EXIT"), "Final output was lost");
            }
        }
        private static void NativeBackpressure(string probe)
        {
            var session = ConPtySession.StartProcess(probe, "flood", Path.GetDirectoryName(probe), 80, 24);
            try
            {
                var timer = Stopwatch.StartNew();
                var queue = (ICollection)typeof(ConPtySession).GetField("output", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(session);
                object sync = typeof(ConPtySession).GetField("outputLock", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(session);
                bool full = false;
                while (timer.ElapsedMilliseconds < 10000 && !full) { lock (sync) full = queue.Count == 128; Thread.Sleep(10); }
                Assert(full, "Native output did not reach backpressure");
                session.Dispose(); session.Dispose();
                foreach (string field in new[] { "readerThread", "writerThread", "closeThread" })
                {
                    var thread = (Thread)typeof(ConPtySession).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(session);
                    Assert(thread.Join(5000), "Native worker did not terminate: " + field);
                }
            }
            finally { session.Dispose(); }
        }
        private static void NativeChildren(string probe)
        {
            var session = ConPtySession.StartProcess(probe, "child", Path.GetDirectoryName(probe), 80, 24);
            int child = 0;
            try
            {
                var screen = Attach(session, 80, 24);
                WaitFor(session, screen, "CHILD:");
                var timer = Stopwatch.StartNew();
                Match match;
                do { Pump(session, screen); match = Regex.Match(screen.GetTranscript(), @"CHILD:(\d+)"); Thread.Sleep(10); }
                while (!match.Success && timer.ElapsedMilliseconds < 3000);
                Assert(match.Success, "Child PID was missing"); child = int.Parse(match.Groups[1].Value);
                session.Dispose();
                timer.Restart();
                while (IsAlive(child) && timer.ElapsedMilliseconds < 5000) Thread.Sleep(10);
                Assert(!IsAlive(child), "Child survived job cleanup");
            }
            finally
            {
                session.Dispose();
                if (child != 0 && IsAlive(child)) { using (Process process = Process.GetProcessById(child)) process.Kill(); }
            }
        }
        private static bool IsAlive(int id) { try { using (Process process = Process.GetProcessById(id)) return !process.HasExited; } catch (ArgumentException) { return false; } }
        private static void NativeStartupFailure(string probe)
        {
            bool failed = false;
            try { using (ConPtySession.StartProcess(probe, "", Path.Combine(Path.GetDirectoryName(probe), "missing"), 80, 24)) { } }
            catch (System.ComponentModel.Win32Exception) { failed = true; }
            Assert(failed, "Invalid working directory did not fail");
            using (var session = ConPtySession.StartProcess(probe, "", Path.GetDirectoryName(probe), 80, 24))
            { var screen = Attach(session, 80, 24); WaitFor(session, screen, "READY|"); Send(session, "\x04"); DrainExit(session, screen); }
        }

        private static void CodexStartup()
        {
            using (var session = ConPtySession.Start("PowerShell", "codex --no-daemon --sandbox read-only", Environment.CurrentDirectory, 100, 30))
            {
                var screen = Attach(session, 100, 30);
                var timer = Stopwatch.StartNew();
                bool seen = false;
                while (timer.ElapsedMilliseconds < 15000)
                {
                    Pump(session, screen);
                    string text = screen.GetText();
                    if (text.Contains("OpenAI Codex") || text.Contains("Welcome to Codex") || text.Contains("Sign in with ChatGPT") ||
                        text.IndexOf("trust this", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("trust the contents", StringComparison.OrdinalIgnoreCase) >= 0)
                    { seen = true; break; }
                    int code;
                    if (session.TryGetExitCode(out code)) break;
                    Thread.Sleep(10);
                }
                File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "Temp", "CodexInteractiveSmoke.txt"), screen.GetTranscript());
                Assert(seen, "Codex did not display its interactive UI: " + screen.GetTranscript());
                Assert(!screen.GetTranscript().Contains("stdin is not a terminal"), "Codex rejected the console");
                Assert(!screen.GetTranscript().Contains("Error finding codex home"), "Codex could not find its home directory");
            }
        }
        private static TerminalScreen Attach(ConPtySession session, int columns, int rows)
        {
            var screen = new TerminalScreen(columns, rows); screen.Reply = text => Send(session, text); return screen;
        }
        private static void Send(ConPtySession session, string text) { string error; Assert(session.TrySend(text, out error), "Native input failed: " + error); }
        private static void Pump(ConPtySession session, TerminalScreen screen) { string text; while (session.TryDequeue(out text)) screen.Feed(text); }
        private static void WaitFor(ConPtySession session, TerminalScreen screen, string marker)
        {
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 10000)
            {
                Pump(session, screen);
                if (screen.GetTranscript().Contains(marker)) return;
                int code;
                if (session.TryGetExitCode(out code)) break;
                Thread.Sleep(10);
            }
            throw new Exception("Native output missing " + marker + ": " + screen.GetTranscript() + " failure=" + session.Failure);
        }
        private static void DrainExit(ConPtySession session, TerminalScreen screen)
        {
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 10000)
            {
                Pump(session, screen); int code;
                if (session.TryGetExitCode(out code)) { Assert(code == 0, "Native child failed: " + code); return; }
                Thread.Sleep(10);
            }
            throw new Exception("Native child did not exit");
        }
    }
}
