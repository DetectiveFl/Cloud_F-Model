using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SteamKit2;
using SteamKit2.Authentication;
using SteamKit2.CDN;

namespace FModel.Services.Steam;

internal sealed class SteamSession : IDisposable
{
    private readonly SteamClient client = new();
    private readonly Client cdn;
    private readonly CallbackManager callbacks;
    private readonly CancellationTokenSource stop = new();
    private readonly SteamApps apps;
    private readonly SteamContent content;
    private readonly SteamUser user;
    private readonly TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<EResult> loggedIn = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private record Token(string Username, string Refresh);
    private record LegacySession(string Username, string RefreshToken);
    private static string TokenFile => SteamOptions.PathFor("steam_token.json");
    public bool Online => client.IsConnected && loggedIn.Task.IsCompletedSuccessfully && loggedIn.Task.Result == EResult.OK;

    public SteamSession()
    {
        cdn = new Client(client);
        apps = client.GetHandler<SteamApps>();
        content = client.GetHandler<SteamContent>();
        user = client.GetHandler<SteamUser>();
        callbacks = new CallbackManager(client);
        callbacks.Subscribe<SteamClient.ConnectedCallback>(_ => connected.TrySetResult());
        callbacks.Subscribe<SteamClient.DisconnectedCallback>(_ =>
        {
            connected.TrySetException(new IOException("Steam disconnected"));
            loggedIn.TrySetException(new IOException("Steam disconnected"));
        });
        callbacks.Subscribe<SteamUser.LoggedOnCallback>(x => loggedIn.TrySetResult(x.Result));
        Task.Run(() =>
        {
            while (!stop.IsCancellationRequested) callbacks.RunWaitCallbacks(TimeSpan.FromMilliseconds(100));
        });
    }

    private static async Task<Token> Import(string path)
    {
        var saved = JsonSerializer.Deserialize<LegacySession>(await File.ReadAllTextAsync(path));
        if (string.IsNullOrEmpty(saved?.Username) || string.IsNullOrEmpty(saved.RefreshToken))
            throw new InvalidDataException("Invalid TotFastGrabber session");
        return new Token(saved.Username, saved.RefreshToken);
    }

    public async Task Login(bool interactive, string retry)
    {
        Token token = null;
        if (retry == null && File.Exists(TokenFile))
        {
            try
            {
                var cipher = JsonSerializer.Deserialize<byte[]>(File.ReadAllText(TokenFile));
                token = JsonSerializer.Deserialize<Token>(ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException or ArgumentException) { }
        }
        bool fresh = token == null;
        if (fresh && !interactive) throw new IOException("Steam → Войти повторно");
        if (fresh && retry == null && Environment.GetCommandLineArgs().Contains("--import-tot"))
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "TOTFastGrabber", "TotFastGrabber", "steam_token.json");
            if (File.Exists(path)) token = await Import(path);
        }
        client.Connect();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(30));
        if (token == null)
        {
            var login = SteamLoginWindow.Prompt(retry, client.Authentication);
            if (login.Qr != null) token = new Token(login.Qr.AccountName, login.Qr.RefreshToken);
            else if (login.SessionFile != null) token = await Import(login.SessionFile);
            else
            {
                var auth = await client.Authentication.BeginAuthSessionViaCredentialsAsync(new AuthSessionDetails
                {
                    Username = login.Name, Password = login.Password, IsPersistentSession = true,
                    Authenticator = login.Guard
                });
                var result = await auth.PollingWaitForResultAsync(stop.Token).WaitAsync(TimeSpan.FromMinutes(3));
                token = new Token(result.AccountName, result.RefreshToken);
            }
        }
        user.LogOn(new SteamUser.LogOnDetails { Username = token.Username, AccessToken = token.Refresh, ShouldRememberPassword = true });
        var code = await loggedIn.Task.WaitAsync(TimeSpan.FromSeconds(40));
        if (code != EResult.OK)
        {
            if (!fresh && code is EResult.Expired or EResult.InvalidPassword or EResult.AccessDenied or EResult.Revoked)
                File.Delete(TokenFile);
            throw new AuthenticationException($"Steam login: {code}", code);
        }
        if (fresh)
        {
            var cipher = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(token), null, DataProtectionScope.CurrentUser);
            File.WriteAllText(TokenFile, JsonSerializer.Serialize(cipher));
        }
    }

    public async Task<ulong> Latest(SteamOptions o)
    {
        var pics = await apps.PICSGetProductInfo(new SteamApps.PICSRequest(o.App), null);
        foreach (var result in pics.Results)
            if (result.Apps.TryGetValue(o.App, out var info) &&
                ulong.TryParse(info.KeyValues["depots"][o.Depot.ToString()]["manifests"][o.Branch]["gid"].Value, out var gid) && gid != 0)
                return gid;
        throw new IOException("Steam PICS: no manifest for this app, depot and branch.");
    }

    public async Task<(DepotManifest, ChunkCache)> Download(SteamOptions o, ulong id)
    {
        var key = await apps.GetDepotDecryptionKey(o.Depot, o.App);
        if (key.Result != EResult.OK) throw new IOException($"Steam depot {o.Depot}: {key.Result}");
        var servers = (await content.GetServersForSteamPipe()).Take(5).ToArray();
        var code = await content.GetManifestRequestCode(o.Depot, o.App, id, o.Branch);
        if (code == 0) throw new IOException($"Steam denied manifest {id}");
        Exception last = null;
        foreach (var server in servers)
        {
            try
            {
                var manifest = await cdn.DownloadManifestAsync(o.Depot, id, code, server, key.DepotKey);
                return (manifest, new ChunkCache(async chunk =>
                {
                    var buffer = new byte[chunk.UncompressedLength];
                    Exception error = null;
                    foreach (var host in servers)
                    {
                        try
                        {
                            if (await cdn.DownloadDepotChunkAsync(o.Depot, chunk, host, buffer, key.DepotKey) == buffer.Length)
                                return buffer;
                        }
                        catch (Exception e) { error = e; }
                    }
                    throw new IOException("Steam CDN chunk unavailable", error);
                }));
            }
            catch (Exception e) { last = e; }
        }
        throw new IOException($"Steam CDN manifest {id}: {last?.Message}", last);
    }

    public void Dispose()
    {
        stop.Cancel();
        client.Disconnect();
        cdn.Dispose();
    }
}
