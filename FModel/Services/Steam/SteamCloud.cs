using CUE4Parse.FileProvider.Objects;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Readers;
using FModel.Views.Resources.Controls;

namespace FModel.Services.Steam;

internal static class SteamCloud
{
    private static SteamSession session;
    private static readonly SemaphoreSlim gate = new(1);
    private static SteamOptions mounted;
    private static bool busy, started, paused, pending;
    private static string lastError;
    public static ulong Current => mounted?.Id ?? 0;
    private static void Log(string text, bool error = false) =>
        FLogger.Append(error ? ELog.Error : ELog.Information, () => FLogger.Text(text, Constants.WHITE, true));

    private static async Task<SteamSession> Connect(bool interactive, bool force = false)
    {
        if (!force && session?.Online == true) return session;
        string retry = force ? "Вход в Steam" : null;
        while (true)
        {
            var candidate = new SteamSession();
            try
            {
                await candidate.Login(interactive, retry);
                session?.Dispose();
                session = candidate;
                return session;
            }
            catch (SteamKit2.Authentication.AuthenticationException ex) when (interactive)
            {
                retry = $"Steam: {ex.Result}. Проверьте логин или выберите другую сессию.";
            }
            catch (Exception ex) when (interactive && ex is System.Text.Json.JsonException or InvalidDataException)
            {
                retry = "Не удалось прочитать сессию TotFastGrabber. Войдите вручную.";
            }
            finally
            {
                if (candidate != session) candidate.Dispose();
            }
        }
    }

    internal static Task<ulong> Latest(SteamOptions options) => Task.Run(async () =>
    {
        await gate.WaitAsync();
        try
        {
            var live = await (await Connect(true)).Latest(options).WaitAsync(TimeSpan.FromSeconds(30));
            options.Remember(live, true);
            return live;
        }
        finally { gate.Release(); }
    });

    internal static async Task SignIn()
    {
        if (busy || !ApplicationService.ApplicationView.Status.IsReady) return;
        busy = true;
        try
        {
            await Task.Run(async () =>
            {
                await gate.WaitAsync();
                try
                {
                    await Connect(true, true);
                    mounted = null;
                }
                finally { gate.Release(); }
            });
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Log(ex.Message, true); return; }
        finally { busy = false; }
        await Start();
    }

    internal static async Task Start()
    {
        if (!started)
        {
            started = true;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += async (_, _) => await Refresh(pending);
            timer.Start();
            Application.Current.Exit += (_, _) => { timer.Stop(); session?.Dispose(); };
        }
        pending = true;
        paused = false;
        await Refresh(true);
    }

    private static async Task Refresh(bool initial)
    {
        var app = ApplicationService.ApplicationView;
        if (busy || paused || !SteamOptions.Active || !app.Status.IsReady || (!initial && Application.Current.MainWindow?.IsEnabled != true)) return;
        busy = true;
        try
        {
            pending = false;
            var options = SteamOptions.Load();
            if (!initial && options.Id != 0) return;
            if (initial) Log("Steam • Connecting and checking manifest list…");
            var target = await Task.Run(async () =>
            {
                await gate.WaitAsync();
                try
                {
                    var steam = await Connect(initial);
                    try
                    {
                        var id = await steam.Latest(options).WaitAsync(TimeSpan.FromSeconds(20));
                        options.Remember(id, true);
                        return options.Id == 0 ? options with { Id = id } : options;
                    }
                    catch (Exception ex) when (options.Id != 0)
                    {
                        Log(ex.Message, true);
                        return options;
                    }
                }
                finally { gate.Release(); }
            });
            if (target == mounted || SteamOptions.Load() != options) return;
            if (ViewModels.ExportSessionViewModel.Instance.IsRunning || !app.Status.IsReady)
            {
                pending |= initial;
                return;
            }
            await ApplicationService.ThreadWorkerView.Begin(ct =>
            {
                app.Status.UpdateStatusLabel($"Steam manifest {target.Id}", "Mounting");
                var vm = app.CUE4Parse;
                var next = new StreamedFileProvider("OPP", vm.Provider.Versions, StringComparer.OrdinalIgnoreCase)
                {
                    ReadNaniteData = true, ReadShaderMaps = vm.Provider.ReadShaderMaps,
                    ReadScriptData = vm.Provider.ReadScriptData, MappingsContainer = vm.Provider.MappingsContainer
                };
                try
                {
                    var (manifest, cache) = session.Download(target, target.Id).WaitAsync(TimeSpan.FromMinutes(2), ct).GetAwaiter().GetResult();
                    var (archiveCount, looseCount) = Mount(next, manifest.Files, cache, target.Key, ct);
                    // PostMount reads game INIs. Defer those payloads until the first inspection.
                    ct.ThrowIfCancellationRequested();
                    if (next.Files.Count == 0 || next.MountedVfs.Count == 0) throw new IOException("Empty Steam tree. Check depot, AES and UE version.");
                    if (options.Id != 0) options.Remember(target.Id, false);
                    if (SteamOptions.Load() != options) { next.Dispose(); return; }
                    var entries = next.Files.Values.Where(x => !x.IsUePackagePayload).ToList();
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        vm.UseSteam(next);
                        vm.GameDirectory.AddLooseFiles(looseCount);
                        mounted = target;
                        app.ManifestChanged();
                        app.SelectedLeftTabIndex = 1;
                        app.IsAssetsExplorerVisible = true;
                        vm.AssetsFolder.BulkPopulate(entries);
                    });
                    long last = cache.Bytes;
                    cache.Progress = bytes =>
                    {
                        if (bytes - Interlocked.Read(ref last) < 8 * 1048576) return;
                        Interlocked.Exchange(ref last, bytes);
                        Application.Current.Dispatcher.InvokeAsync(() => Log($"Steam CDN • {bytes / 1048576d:F2} MiB"));
                    };
                    Serilog.Log.Information("Steam {Manifest} mounted {Count} packages, CDN {Bytes} bytes", target.Id, entries.Count, last);
                    Log($"Steam {target.Id} • {next.MountedVfs.Count}/{archiveCount} archives • {entries.Count:N0} files • CDN {last / 1048576d:F2} MiB");
                    lastError = null;
                }
                catch
                {
                    if (vm.Provider != next) next.Dispose();
                    throw;
                }
            });
        }
        catch (OperationCanceledException) { paused = true; Log("Steam → Войти повторно"); }
        catch (Exception ex)
        {
            if (initial && session?.Online != true) paused = true;
            if (lastError != ex.Message) Log($"Steam • {ex.Message}", true);
            lastError = ex.Message;
        }
        finally { busy = false; }
    }

    internal static (int Archives, int Loose) Mount(StreamedFileProvider next, IEnumerable<SteamKit2.DepotManifest.FileData> source,
        ChunkCache cache, string aes, CancellationToken ct)
    {
        var files = source.ToDictionary(f => f.FileName.Replace('\\','/'), StringComparer.OrdinalIgnoreCase);
        // Chromium resource bundles use the same suffix but have no Unreal index.
        var archives = files.Keys.Where(x => !x.Contains("/ThirdParty/CEF", StringComparison.OrdinalIgnoreCase))
            .Where(x => Path.GetExtension(x).ToLowerInvariant() is ".pak" or ".utoc").ToList();
        foreach (var name in archives)
        {
            ct.ThrowIfCancellationRequested();
            next.RegisterVfs(name, [new SteamCdnPakStream(files[name], cache)],
                path => new FStreamArchive(path, new SteamCdnPakStream(files[path.Replace('\\','/')], cache), next.Versions));
        }
        next.Initialize();
        if (next.UnloadedVfs.Count != archives.Count)
            throw new IOException($"Steam • Registered {next.UnloadedVfs.Count}/{archives.Count} archives. Check the log.");
        var key = new FAesKey(aes);
        next.SubmitKeys(next.UnloadedVfs.Select(x => x.EncryptionKeyGuid).Distinct()
            .Select(guid => KeyValuePair.Create(guid, key)));
        next.Mount();
        if (next.UnloadedVfs.Any(x => x.HasDirectoryIndex))
            throw new IOException("Unable to mount all Steam archives. Check AES, connection and UE version.");
        var loose = files.Where(x => x.Key.Contains("/Content/", StringComparison.OrdinalIgnoreCase)
            && x.Value.TotalSize > 0 && !next.Files.ContainsKey(x.Key)
            && Path.GetExtension(x.Key).ToLowerInvariant() is not (".pak" or ".utoc" or ".ucas" or ".sig"))
            .ToDictionary(x => x.Key, x => (GameFile)new SteamAsset(x.Key, x.Value, cache, next.Versions), next.PathComparer);
        next.Files.AddFiles(loose);
        return (archives.Count, loose.Count);
    }
}
