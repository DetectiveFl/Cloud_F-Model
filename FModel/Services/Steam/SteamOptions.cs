using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;

namespace FModel.Services.Steam;

internal record Preset(string name, string manifestId)
{
    public override string ToString() => manifestId == "" ? name : $"{name}   ·   {manifestId}";
}

internal record SteamOptions(uint App = 1304930, uint Depot = 1304931, string Branch = "public",
    string Key = "0x613E92E0F3CE880FC652EC86254E2581126AE86D63BA46550FB2CE0EC2EDA439", ulong Id = 0)
{
    public const string DirectoryId = "steam-cloud.manifest";
    public static bool Active => Settings.UserSettings.Default.GameDirectory == DirectoryId;
    public static string PathFor(string file) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FModel", "Steam", file);
    private static string Config => PathFor("steam_settings.json");
    private string History => PathFor(App == 1304930 && Depot == 1304931 && Branch == "public"
        ? "steam_manifests.json" : $"steam_{App}_{Depot}_{Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(Branch))}.json");

    public static SteamOptions Load()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Config)!);
        return File.Exists(Config) ? JsonConvert.DeserializeObject<SteamOptions>(File.ReadAllText(Config)) ?? new() : new();
    }

    private static void Write(string path, object data)
    {
        File.WriteAllText(path + ".tmp", JsonConvert.SerializeObject(data, Formatting.Indented));
        File.Move(path + ".tmp", path, true);
    }
    public void Save() => Write(Config, this);

    public List<Preset> Read()
    {
        if (!File.Exists(History))
        {
            if (Path.GetFileName(History) == "steam_manifests.json")
            {
                using var seed = Assembly.GetExecutingAssembly().GetManifestResourceStream("FModel.steam_manifests.json");
                if (seed != null)
                {
                    using var reader = new StreamReader(seed);
                    File.WriteAllText(History, reader.ReadToEnd());
                }
                else Write(History, Array.Empty<Preset>());
            }
            else Write(History, Array.Empty<Preset>());
        }
        return JsonConvert.DeserializeObject<List<Preset>>(File.ReadAllText(History)) ?? [];
    }

    public void Remember(ulong id, bool latest)
    {
        var list = Read();
        var key = id.ToString();
        var found = list.FirstOrDefault(x => x.manifestId == key);
        if (found != null && (!latest || list[0] == found)) return;
        list.RemoveAll(x => x.manifestId == key);
        var item = found ?? new Preset(latest ? DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'") : "Manual", key);
        if (latest) list.Insert(0, item);
        else list.Add(item);
        Write(History, list);
    }
}
