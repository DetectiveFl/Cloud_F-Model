using System.IO;
using System.Text;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Versions;
using FModel.Services.Steam;
using FModel.ViewModels;
using K4os.Compression.LZ4.Streams;
using SteamKit2;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}

// Unreal pak v7. Keep payload and index in separate simulated CDN chunks.
static byte[] Pak(string name)
{
    using var memory = new MemoryStream();
    using var w = new BinaryWriter(memory);
    void FString(string s) { w.Write(s.Length + 1); w.Write(Encoding.ASCII.GetBytes(s + "\0")); }
    void Entry() { w.Write(0L); w.Write(4L); w.Write(4L); w.Write(0); w.Write(new byte[25]); }
    Entry();
    w.Write("TEST"u8);
    memory.Position = 4096;
    FString("../../../OPP/Content/");
    w.Write(1);
    FString(name);
    Entry();
    var size = memory.Position - 4096;
    w.Write(new byte[1024]); w.Write(new byte[17]);
    w.Write(0x5a6f12e1);
    w.Write(7);
    w.Write(4096L);
    w.Write(size);
    w.Write(new byte[20]);
    return memory.ToArray();
}

var calls = new int[4];
var chunks = new List<byte[]>();
var cache = new ChunkCache(async c =>
{
    var n = c.ChunkID[0];
    Interlocked.Increment(ref calls[n]);
    await Task.Delay(20);
    return chunks[n];
});
using var provider = new StreamedFileProvider("OPP", new VersionContainer(EGame.GAME_OutlastTrials), StringComparer.OrdinalIgnoreCase);
var files = new List<DepotManifest.FileData>();
for (var i = 0; i < 2; i++)
{
    var pak = Pak($"File{i}.txt");
    var file = new DepotManifest.FileData($"{i}.pak", new byte[20], 0, (ulong)pak.Length, new byte[20], "", false, 2);
    foreach (var part in new[] { pak[..4096], pak[4096..] })
    {
        var length = (uint)part.Length;
        file.Chunks.Add(new DepotManifest.ChunkData([(byte)chunks.Count], 0, (ulong)(chunks.Count % 2 * 4096), length, length));
        chunks.Add(part);
    }
    files.Add(file);
}
FModel.Services.Steam.SteamCloud.Mount(provider, files, cache, new SteamOptions().Key, CancellationToken.None);
Check(provider.Files.Count == 2 && calls.SequenceEqual(new[]{0,1,0,1}), "two archives, index chunks only");
var asset = provider["OPP/Content/File0.txt"];
var reads = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => asset.Read())));
Check(reads.All(x => Encoding.ASCII.GetString(x) == "TEST") && calls.SequenceEqual(new[]{1,1,0,1}), "20 concurrent readers share a chunk");
Check(cache.Bytes == chunks.SkipLast(1).Where((_, i) => i != 2).Sum(x => x.Length) + chunks[3].Length, "CDN byte counter");
var temp = Directory.CreateTempSubdirectory();
try
{
    string Snapshot(string name, string extra, int size)
    {
        var path = Path.Combine(temp.FullName, name);
        using var file = File.Create(path);
        using var writer = new BinaryWriter(LZ4Stream.Encode(file));
        writer.Write(BackupManagerViewModel.FBKP_MAGIC);
        writer.Write((byte)EBackupVersion.Latest);
        writer.Write(2);
        foreach (var pathName in new[] { "OPP/A", extra }) { writer.Write((long)size); writer.Write(false); writer.Write(pathName); }
        return path;
    }
    var diff = BackupDiff.Compare(Snapshot("a","old",1), Snapshot("b","new",2), Path.Combine(temp.FullName,"diff.tsv"));
    Check(diff == "New 1 • Modified 1 • Removed 1", "compressed FBKP comparison");
}
finally { temp.Delete(true); }


var stream = new SteamCdnPakStream(files[0], cache);
stream.Seek(4094, SeekOrigin.Begin);
var clone = (SteamCdnPakStream)stream.Clone();
var span = new byte[8];
clone.ReadExactly(span);
Check(stream.Position == 4094 && clone.Position == 4102 && span.SequenceEqual(Pak("File0.txt")[4094..4102]), "independent cursors and cross-chunk read");
stream.Seek(-2, SeekOrigin.End);
Check(stream.Read(span,0,8) == 2 && stream.Read(span,0,1) == 0, "short read and EOF");
int attempts = 0;
var flaky = new ChunkCache(c => ++attempts == 1 ? Task.FromException<byte[]>(new IOException()) : Task.FromResult(chunks[0]));
try { flaky.Read(files[0].Chunks[0]); throw new Exception("missing error"); }
catch (IOException) { }
Check(flaky.Read(files[0].Chunks[0]) == chunks[0] && attempts == 2, "failed requests can be retried");
var fileList = new List<DepotManifest.FileData>(files);
var movie = new DepotManifest.FileData("OPP/Content/Movies/test.bk2", new byte[20], 0, 4096, new byte[20], "", false, 1);
movie.Chunks.Add(files[1].Chunks[0]);
fileList.Add(movie);
using var second = new StreamedFileProvider("OPP", new VersionContainer(EGame.GAME_OutlastTrials), StringComparer.OrdinalIgnoreCase);
var mounted = FModel.Services.Steam.SteamCloud.Mount(second, fileList, cache, new SteamOptions().Key, CancellationToken.None);
Check(mounted == (2,1) && calls[2] == 0 && second[movie.FileName].Read().Length == 4096 && calls[2] == 1, "loose media read only on demand");
var png = SteamLoginWindow.RenderQr("https://example.invalid/test");
Check(png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), "QR renderer produces PNG offline");
