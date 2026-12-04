// Host-shared source: Host~/Build-Host.ps1 also compiles this file with Windows PowerShell 5.1 Add-Type (C# 5).
// Keep it C# 5 compatible (no string interpolation, ?., nameof, expression-bodied members, etc.). See README "호스트 빌드 제약".
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace UnityTerminal
{
    internal enum HostCommandKind : byte { PrimaryInput, InteractiveInput, StartInteractive, StopInteractive, Resize, ClearPrimary, Shutdown, SystemMessage }
    [Serializable]
    internal sealed class HostCommand
    {
        public long Sequence;
        public HostCommandKind Kind;
        public string Id = "", Text = "";
        public int Columns, Rows;
    }
    internal sealed class HostState
    {
        public int HostPid, PrimaryPid, InteractivePid, BufferVersion, ScreenVersion, PrimaryExitCode, InteractiveExitCode;
        // History position (TerminalScreen.HistoryEpoch/HistoryEnd) a receiver holds after reading Screen.
        public int ScreenHistoryEpoch, ScreenHistoryEnd;
        public long HostStartTicks, Acknowledged;
        public bool PrimaryExited, InteractiveActive, InteractiveExited;
        public string InteractiveId = "", Failure = "", InteractiveFailure = "", Notice = "";
        public byte[] Buffer, Screen;
    }
    internal static class TerminalHostProtocol
    {
        // Fields added later go at the end of a message: a host built before them ignores what follows, and a
        // reader finding nothing there uses the old meaning. A running host survives an editor update this way.
        internal const int Version = 1;
        // historyEnd from ReadCommands for an editor before history deltas: send the screen in the earlier format.
        internal const int LegacyClient = int.MinValue;
        private const int MaxFrame = 16 * 1024 * 1024;

        // The shell prompt (an interactive session with an empty command) runs PromptSetup first. Each time
        // PSReadLine is about to read a line it writes CSI < 99 u, popping every kitty keyboard flag an app left
        // (TerminalScreen.KeyboardFlags): an app that exits without popping (killed, crashed) would otherwise keep
        // Shift+Enter as CSI 13 ; 2 u, which PSReadLine, reading console key records, does not understand. Apps
        // that use the flags push them again when they start. Wrapping PSConsoleHostReadLine keeps the user's prompt
        // function untouched; $? is passed on (Write-Error -ErrorAction Ignore only sets it to false) so PSReadLine
        // still sees whether the last command failed. Without PSReadLine nothing is wrapped. Runs in Windows
        // PowerShell 5.1 and PowerShell 7.
        internal const string PromptSetup =
            "if (-not (Get-Module PSReadLine)) { Import-Module PSReadLine -ErrorAction SilentlyContinue }\n" +
            "if (Test-Path Function:\\PSConsoleHostReadLine) {\n" +
            "  $global:__UnityTerminalReadLine = $function:PSConsoleHostReadLine\n" +
            "  function global:PSConsoleHostReadLine {\n" +
            "    $unityTerminalStatus = $?\n" +
            "    [Console]::Write([char]27 + '[<99u')\n" +
            "    if (-not $unityTerminalStatus) { Write-Error '' -ErrorAction Ignore }\n" +
            "    & $global:__UnityTerminalReadLine\n" +
            "  }\n" +
            "}\n";
        internal static void WriteFrame(Stream stream, Action<BinaryWriter> write)
        {
            using (var memory = new MemoryStream())
            {
                using (var writer = new BinaryWriter(memory, Encoding.UTF8, true)) { writer.Write(Version); write(writer); }
                if (memory.Length > MaxFrame) throw new InvalidDataException("Terminal message is too large.");
                byte[] size = BitConverter.GetBytes((int)memory.Length);
                stream.Write(size, 0, size.Length); memory.Position = 0; memory.CopyTo(stream); stream.Flush();
            }
        }
        internal static BinaryReader ReadFrame(Stream stream)
        {
            byte[] size = ReadExactly(stream, 4);
            int length = BitConverter.ToInt32(size, 0);
            if (length < 4 || length > MaxFrame) throw new InvalidDataException("Invalid terminal message length.");
            var reader = new BinaryReader(new MemoryStream(ReadExactly(stream, length)), Encoding.UTF8);
            if (reader.ReadInt32() != Version) { reader.Dispose(); throw new InvalidDataException("Terminal host protocol changed. Restart Terminal."); }
            return reader;
        }
        private static byte[] ReadExactly(Stream stream, int size)
        {
            var bytes = new byte[size]; int offset = 0;
            while (offset < size) { int count = stream.Read(bytes, offset, size - offset); if (count == 0) throw new EndOfStreamException(); offset += count; }
            return bytes;
        }
        // historyEpoch/historyEnd: the screen history the client holds (-1 end: none, send all of it).
        internal static void WriteCommands(BinaryWriter writer, int bufferVersion, int screenVersion, string screenId, int historyEpoch, int historyEnd, List<HostCommand> commands)
        {
            writer.Write(bufferVersion); writer.Write(screenVersion); writer.Write(screenId ?? ""); writer.Write(commands.Count);
            foreach (HostCommand command in commands)
            {
                writer.Write(command.Sequence); writer.Write((byte)command.Kind); writer.Write(command.Id); writer.Write(command.Text);
                writer.Write(command.Columns); writer.Write(command.Rows);
            }
            writer.Write(historyEpoch); writer.Write(historyEnd);
        }
        internal static List<HostCommand> ReadCommands(BinaryReader reader, out int bufferVersion, out int screenVersion, out string screenId, out int historyEpoch, out int historyEnd)
        {
            bufferVersion = reader.ReadInt32(); screenVersion = reader.ReadInt32(); screenId = reader.ReadString();
            int count = reader.ReadInt32();
            if (count < 0 || count > 1024) throw new InvalidDataException("Too many terminal commands.");
            var commands = new List<HostCommand>(); int characters = 0;
            for (int i = 0; i < count; i++)
            {
                var command = new HostCommand { Sequence = reader.ReadInt64(), Kind = (HostCommandKind)reader.ReadByte(), Id = reader.ReadString(),
                    Text = reader.ReadString(), Columns = reader.ReadInt32(), Rows = reader.ReadInt32() };
                characters += command.Text.Length;
                if (characters > 262144 || command.Id.Length > 128) throw new InvalidDataException("Terminal input is too large.");
                commands.Add(command);
            }
            // An editor before history deltas sends no position and reads only the earlier screen format.
            historyEpoch = 0; historyEnd = LegacyClient;
            if (reader.BaseStream.Position < reader.BaseStream.Length) { historyEpoch = reader.ReadInt32(); historyEnd = reader.ReadInt32(); }
            return commands;
        }
        internal static void WriteState(BinaryWriter writer, HostState state)
        {
            writer.Write(state.HostPid); writer.Write(state.HostStartTicks); writer.Write(state.PrimaryPid); writer.Write(state.InteractivePid);
            writer.Write(state.Acknowledged); writer.Write(state.BufferVersion); writer.Write(state.ScreenVersion);
            writer.Write(state.PrimaryExited); writer.Write(state.PrimaryExitCode); writer.Write(state.InteractiveActive);
            writer.Write(state.InteractiveExited); writer.Write(state.InteractiveExitCode); writer.Write(state.InteractiveId);
            writer.Write(state.Failure ?? ""); writer.Write(state.InteractiveFailure ?? "");
            writer.Write(state.Notice ?? "");
            WriteBytes(writer, state.Buffer); WriteBytes(writer, state.Screen);
            writer.Write(state.ScreenHistoryEpoch); writer.Write(state.ScreenHistoryEnd);
        }
        internal static HostState ReadState(BinaryReader reader)
        {
            var state = new HostState { HostPid = reader.ReadInt32(), HostStartTicks = reader.ReadInt64(), PrimaryPid = reader.ReadInt32(), InteractivePid = reader.ReadInt32(),
                Acknowledged = reader.ReadInt64(), BufferVersion = reader.ReadInt32(), ScreenVersion = reader.ReadInt32(), PrimaryExited = reader.ReadBoolean(), PrimaryExitCode = reader.ReadInt32(),
                InteractiveActive = reader.ReadBoolean(), InteractiveExited = reader.ReadBoolean(), InteractiveExitCode = reader.ReadInt32(), InteractiveId = reader.ReadString(),
                Failure = reader.ReadString(), InteractiveFailure = reader.ReadString(), Notice = reader.ReadString(), Buffer = ReadBytes(reader), Screen = ReadBytes(reader), ScreenHistoryEnd = -1 };
            // A host before history deltas sends whole histories and no position.
            if (reader.BaseStream.Position < reader.BaseStream.Length) { state.ScreenHistoryEpoch = reader.ReadInt32(); state.ScreenHistoryEnd = reader.ReadInt32(); }
            return state;
        }
        private static void WriteBytes(BinaryWriter writer, byte[] bytes) { writer.Write(bytes == null ? 0 : bytes.Length); if (bytes != null) writer.Write(bytes); }
        private static byte[] ReadBytes(BinaryReader reader)
        {
            int size = reader.ReadInt32(); if (size < 0 || size > MaxFrame) throw new InvalidDataException("Invalid terminal state size.");
            byte[] bytes = reader.ReadBytes(size); if (bytes.Length != size) throw new EndOfStreamException(); return size == 0 ? null : bytes;
        }
        internal static byte[] Encode(Action<BinaryWriter> write)
        {
            using (var memory = new MemoryStream())
            {
                using (var zip = new DeflateStream(memory, CompressionLevel.Fastest, true))
                using (var writer = new BinaryWriter(zip, Encoding.UTF8)) write(writer);
                return memory.ToArray();
            }
        }
        internal static void Decode(byte[] data, Action<BinaryReader> read)
        {
            using (var memory = new MemoryStream(data))
            using (var zip = new DeflateStream(memory, CompressionMode.Decompress))
            using (var reader = new BinaryReader(zip, Encoding.UTF8)) read(reader);
        }
    }
}
