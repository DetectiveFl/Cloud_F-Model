using System.IO;
using CUE4Parse.Compression;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using SteamKit2;

namespace FModel.Services.Steam;

internal sealed class SteamAsset(string path, DepotManifest.FileData file, ChunkCache cache, VersionContainer versions)
    : GameFile(path, checked((long)file.TotalSize))
{
    public override bool IsEncrypted => false;
    public override CompressionMethod CompressionMethod => CompressionMethod.None;
    public override FArchive CreateReader(FByteBulkDataHeader? header = null) =>
        new FStreamArchive(Path, new SteamCdnPakStream(file, cache), versions);

    public override byte[] Read(FByteBulkDataHeader? header = null)
    {
        using var stream = new SteamCdnPakStream(file, cache);
        var data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        return data;
    }
}
