using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using K4os.Compression.LZ4.Streams;

namespace FModel.ViewModels;

internal static class BackupDiff
{
    private static Dictionary<string, (long, bool)> Read(string file)
    {
        using var stream = File.OpenRead(file);
        using var header = new BinaryReader(stream);
        var compressed = header.ReadUInt32() == 0x184D2204u;
        stream.Position = 0;
        using var data = compressed ? LZ4Stream.Decode(stream) : (Stream)stream;
        using var reader = new BinaryReader(data);
        if (reader.ReadUInt32() != BackupManagerViewModel.FBKP_MAGIC)
            throw new InvalidDataException("This comparison requires FBKP snapshots with a version header.");
        var version = (EBackupVersion)reader.ReadByte();
        if (version > EBackupVersion.Latest) throw new InvalidDataException("Unsupported FBKP version");
        var count = reader.ReadInt32();
        var result = new Dictionary<string, (long, bool)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < count; i++)
        {
            var value = (reader.ReadInt64(), reader.ReadBoolean());
            var path = reader.ReadString();
            result[version < EBackupVersion.PerfectPath ? path[1..] : path] = value;
        }
        return result;
    }

    public static string Compare(string before, string after, string output)
    {
        var old = Read(before);
        var current = Read(after);
        int added = 0, changed = 0, removed = 0;
        using var writer = new StreamWriter(output);
        writer.WriteLine("Change\tPath");
        foreach (var (path, value) in current)
        {
            if (!old.TryGetValue(path, out var previous)) { writer.WriteLine($"New\t{path}"); added++; }
            else if (previous != value) { writer.WriteLine($"Modified\t{path}"); changed++; }
        }
        foreach (var path in old.Keys.Where(p => !current.ContainsKey(p))) { writer.WriteLine($"Removed\t{path}"); removed++; }
        return $"New {added} • Modified {changed} • Removed {removed}";
    }
}
